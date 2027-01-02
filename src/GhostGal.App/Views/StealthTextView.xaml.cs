using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GhostGal.App.Theming;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Theming;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaFontFamily = System.Windows.Media.FontFamily;
using WpfClipboard = System.Windows.Clipboard;

namespace GhostGal.App.Views;

public sealed record DisguiseLineRow(
    long SequenceId,
    string? Speaker,
    string OriginalText,
    string? TranslatedText,
    string LinePrefix,
    Visibility PrefixVisibility,
    string PrimaryLine,
    string SecondaryLine,
    Visibility SecondaryVisibility,
    string CopyText,
    MediaFontFamily ContentFontFamily,
    double PrefixFontSize,
    double PrimaryFontSize,
    double SecondaryFontSize,
    double PrimaryLineHeight,
    double SecondaryLineHeight,
    FontWeight PrimaryFontWeight,
    MediaBrush PrefixBrush,
    MediaBrush PrimaryBrush,
    MediaBrush SecondaryBrush,
    MediaBrush RowBackground,
    MediaBrush RowBorderBrush,
    Thickness RowBorderThickness,
    CornerRadius RowCornerRadius);

/// <summary>
/// Three zero-idle-CPU office disguise skins (Terminal Build Log, IDE Code Comment, Minimal Reader Strip)
/// hosted as Child 3 WPF HwndSource inside NativeOverlayWindowHost, with a collapsible virtualized 200-entry
/// searchable history drawer, custom typography, and customizable fake header/status titles.
/// </summary>
public partial class StealthTextView : System.Windows.Controls.UserControl
{
    private static readonly MediaFontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    private static readonly MediaFontFamily UiFont = new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    private static readonly SolidColorBrush DarkCommentBrush = CreateFrozenBrush(0x6A, 0x99, 0x55);
    private static readonly SolidColorBrush LightCommentBrush = CreateFrozenBrush(0x00, 0x80, 0x00);
    private static readonly Dictionary<RgbColor, SolidColorBrush> SpeakerBrushCache = new();

    private DisguiseSkinKind _skin = DisguiseSkinKind.Terminal;
    private TranslationMode _translationMode = TranslationMode.OriginalOnly;
    private double _fontSize = GameProfile.DefaultDisguiseFontSize;
    private double _lineHeightMultiplier = GameProfile.DefaultDisguiseLineHeight;
    private string? _customHeaderTitle;
    private string? _customStatusText;
    private bool _autoHideHeaderButtons;
    private bool _isPointerOverSurface;
    private DisguiseLineRow? _contextMenuRowSnapshot;
    private bool _isHistoryDrawerOpen;
    private string _searchQuery = string.Empty;
    private bool _suppressSearchEvent;

    private IReadOnlyList<DialogueHistoryEntry> _history = [];
    private IReadOnlyList<DialogueHistoryEntry> _currentDisplayedEntries = [];
    private int _renderedRowCount;
    private long _lastRenderedSequenceId;
    private string? _lastActiveSearchRenderKey;

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public event Action? PeekRequested;
    public event Action? AdvanceRequested;
    public event Action? ControlCenterRequested;
    public event Action? CycleSkinRequested;
    public event Action? ForceRescanRequested;
    public event Action<long>? RetranslateRequested;
    public event Action<string, string>? AddGlossaryRequested;

    public DisguiseSkinKind ActiveSkin => _skin;
    public bool AutoHideHeaderButtons => _autoHideHeaderButtons;
    public bool AreHeaderButtonsVisible => HeaderActionPanel.IsHitTestVisible && HeaderActionPanel.Opacity > 0.05;
    public bool IsHistoryDrawerOpen => _isHistoryDrawerOpen;
    public string SearchQuery => _searchQuery;
    public int RenderedRowCount => _renderedRowCount;
    public string EffectiveHeaderTitle => TxtSkinHeader.Text;
    public string EffectiveStatusRightText => TxtStatusRight.Text;
    public double EffectiveFontSize => _fontSize;
    public double EffectiveLineHeightMultiplier => _lineHeightMultiplier;

    public IReadOnlyList<DisguiseLineRow> GetRenderedRowsSnapshot() =>
        DialogueLinesList.ItemsSource is IReadOnlyList<DisguiseLineRow> rows ? rows : [];

    public void TriggerCycleSkin() => CycleSkinRequested?.Invoke();
    public void TriggerForceRescan() => ForceRescanRequested?.Invoke();

    public void UpdateHotkeyTooltips(IReadOnlyList<HotkeyBinding> bindings)
    {
        if (bindings is null) return;
        string FormatSuffix(HotkeyAction action)
        {
            var b = bindings.FirstOrDefault(x => x.Action == action);
            return b is not null && b.VirtualKey != 0
                ? $" ({HotkeyFormatter.Format(b.Modifiers, b.VirtualKey)})"
                : string.Empty;
        }

        BtnRescan.ToolTip = $"强制立即重扫当前对话框{FormatSuffix(HotkeyAction.ForceOcrRescan)}";
        BtnCycleSkin.ToolTip = $"循环切换 4 套办公伪装皮肤{FormatSuffix(HotkeyAction.CycleDisguiseSkin)}";
    }

    private static SolidColorBrush ResolveSpeakerBrush(string speaker, ResolvedTheme theme)
    {
        var rgb = SpeakerColorPalette.Resolve(speaker, theme);
        lock (SpeakerBrushCache)
        {
            if (!SpeakerBrushCache.TryGetValue(rgb, out var brush))
            {
                brush = CreateFrozenBrush(rgb.R, rgb.G, rgb.B);
                SpeakerBrushCache[rgb] = brush;
            }
            return brush;
        }
    }

    public StealthTextView()
    {
        InitializeComponent();
        ApplyTheme();
        ApplyDisguiseAppearance(_skin, _fontSize, _lineHeightMultiplier, _customHeaderTitle, _customStatusText);
    }

    public void ApplyTheme()
    {
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: false);
        RebuildRows();
    }

    public void ApplySkin(DisguiseSkinKind skin) =>
        ApplyDisguiseAppearance(skin, _fontSize, _lineHeightMultiplier, _customHeaderTitle, _customStatusText);

    public void ApplyDisguiseAppearance(
        DisguiseSkinKind skin,
        double fontSize,
        double lineHeightMultiplier,
        string? customHeaderTitle,
        string? customStatusText,
        bool autoHideHeaderButtons = false)
    {
        _skin = skin;
        _fontSize = double.IsFinite(fontSize) ? Math.Clamp(fontSize, 10.0, 22.0) : GameProfile.DefaultDisguiseFontSize;
        _lineHeightMultiplier = double.IsFinite(lineHeightMultiplier) ? Math.Clamp(lineHeightMultiplier, 1.0, 2.0) : GameProfile.DefaultDisguiseLineHeight;
        _customHeaderTitle = GameProfile.SanitizeSingleLine(customHeaderTitle, maxLength: 80);
        _customStatusText = GameProfile.SanitizeSingleLine(customStatusText, maxLength: 60);
        _autoHideHeaderButtons = autoHideHeaderButtons;

        (string defaultHeader, string defaultStatus) = GetSkinDefaults(skin);
        TxtSkinHeader.Text = _customHeaderTitle ?? defaultHeader;
        TxtSkinHeader.ToolTip = TxtSkinHeader.Text;
        TxtStatusRight.Text = _customStatusText ?? defaultStatus;
        TxtStatusRight.ToolTip = TxtStatusRight.Text;
        UpdateHeaderActionVisibility();

        RebuildRows();
        if (!(_isHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery)))
        {
            ScrollToLatestDeferred();
        }
    }

    private void UpdateHeaderActionVisibility()
    {
        bool show = !_autoHideHeaderButtons || _isPointerOverSurface || _isHistoryDrawerOpen || HeaderActionPanel.IsKeyboardFocusWithin;
        HeaderActionPanel.IsHitTestVisible = show;
        // Keep Visibility.Hidden instead of Collapsed so header bar height never jitters on hover,
        // and smoothly animate opacity (one-shot 140ms, 0% idle CPU).
        if (show)
        {
            HeaderActionPanel.Visibility = Visibility.Visible;
            MotionHelper.AnimateDouble(HeaderActionPanel, OpacityProperty, 1.0, 140);
        }
        else if (!MotionHelper.AnimationsEnabled || !IsLoaded)
        {
            HeaderActionPanel.BeginAnimation(OpacityProperty, null);
            HeaderActionPanel.Opacity = 0.0;
            HeaderActionPanel.Visibility = Visibility.Hidden;
        }
        else
        {
            MotionHelper.AnimateDouble(HeaderActionPanel, OpacityProperty, 0.0, 140);
        }
    }

    public void SetTranslationMode(TranslationMode mode)
    {
        _translationMode = mode;
        RebuildRows();
        if (!(_isHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery)))
        {
            ScrollToLatestDeferred();
        }
    }

    public void SetHistoryDrawerOpen(bool open)
    {
        _isHistoryDrawerOpen = open;
        HistoryDrawerBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateHeaderActionVisibility();
        UpdateHistoryHeaderBadges();
        RebuildRows();
        if (!open || string.IsNullOrWhiteSpace(_searchQuery))
        {
            ScrollToLatestDeferred();
        }
    }

    public void SetSearchQuery(string? query)
    {
        string normalized = query ?? string.Empty;
        _searchQuery = normalized;

        _suppressSearchEvent = true;
        try
        {
            if (TxtHistorySearch.Text != normalized)
            {
                TxtHistorySearch.Text = normalized;
            }
        }
        finally
        {
            _suppressSearchEvent = false;
        }

        TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(normalized) ? Visibility.Visible : Visibility.Collapsed;
        RebuildRows();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            ScrollToLatestDeferred();
        }
    }

    public string BuildFormattedTranscript(bool includeTimestamps = true)
    {
        var source = _isHistoryDrawerOpen
            ? _currentDisplayedEntries
            : _history;
        return DialogueHistorySearchFilter.FormatTranscript(source, _translationMode, includeTimestamps);
    }

    public void ExportTranscriptToFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Export path cannot be empty.", nameof(filePath));
        }

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string transcript = BuildFormattedTranscript(includeTimestamps: true);
        File.WriteAllText(filePath, transcript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public string BuildFormattedMarkdownTranscript(bool includeTimestamps = true)
    {
        var source = _isHistoryDrawerOpen ? _currentDisplayedEntries : _history;
        return DialogueHistorySearchFilter.FormatMarkdownTranscript(source, _translationMode, includeTimestamps);
    }

    public void ExportMarkdownTranscriptToFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Export path cannot be empty.", nameof(filePath));
        }

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string md = BuildFormattedMarkdownTranscript(includeTimestamps: true);
        File.WriteAllText(filePath, md, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public void UpdateDialogue(IReadOnlyList<DialogueHistoryEntry> history)
    {
        _history = history;
        long latestSeq = history.Count > 0 ? history[^1].SequenceId : 0;
        bool isNewLine = latestSeq > 0 && latestSeq != _lastRenderedSequenceId;
        _lastRenderedSequenceId = latestSeq;

        UpdateHistoryHeaderBadges();
        RebuildRows();

        // Do not auto-scroll away from active search results when new OCR lines arrive!
        bool isActivelySearching = _isHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery);
        if (!isActivelySearching)
        {
            ScrollToLatestDeferred();
            if (isNewLine)
            {
                MotionHelper.AnimateDouble(DialogueLinesList, OpacityProperty, 1.0, 140, from: 0.55);
            }
        }
    }

    public void SetStatusBanner(string? status, bool isError = false)
    {
        TxtStatusLeft.Text = string.IsNullOrWhiteSpace(status) ? "Ready" : status;
        TxtStatusLeft.SetResourceReference(TextBlock.ForegroundProperty, isError ? "WarningSubtleTextBrush" : "TextSecondaryBrush");
    }

    private void UpdateHistoryHeaderBadges()
    {
        BtnHistoryToggle.Content = _isHistoryDrawerOpen
            ? $"收起 ({_history.Count})"
            : $"历史 ({_history.Count})";
    }

    private void RebuildRows()
    {
        bool isDark = ThemeManager.Instance.CurrentResolvedTheme == ResolvedTheme.Dark;
        var primaryBrush = (MediaBrush)Resources["TextPrimaryBrush"];
        var secondaryBrush = (MediaBrush)Resources["TextSecondaryBrush"];
        var mutedBrush = (MediaBrush)Resources["TextMutedBrush"];
        var accentBrush = (MediaBrush)Resources["AccentBrush"];
        var successBrush = (MediaBrush)Resources["SuccessFgBrush"];
        var cardBrush = (MediaBrush)Resources["SurfaceCardBrush"];
        var subtleBorder = (MediaBrush)Resources["BorderSubtleBrush"];

        if (_history.Count == 0)
        {
            _currentDisplayedEntries = [];
            _renderedRowCount = 0;
            _lastActiveSearchRenderKey = null;
            TxtHistoryMatchCount.Text = "0 / 0";
            TxtEmptyHint.Text = "等待对话框内容稳定（8Hz 零空转差分监测中）...";
            TxtEmptyHint.Visibility = Visibility.Visible;
            DialogueLinesList.ItemsSource = Array.Empty<DisguiseLineRow>();
            return;
        }

        IReadOnlyList<DialogueHistoryEntry> sourceEntries;
        bool isActivelySearching = _isHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery);
        if (_isHistoryDrawerOpen)
        {
            sourceEntries = DialogueHistorySearchFilter.Filter(_history, _searchQuery);
        }
        else
        {
            // Keep collapsed live stream ultra-lightweight at latest 40 lines.
            int startIdx = Math.Max(0, _history.Count - 40);
            if (startIdx == 0)
            {
                sourceEntries = _history;
            }
            else
            {
                var slice = new DialogueHistoryEntry[_history.Count - startIdx];
                for (int i = 0; i < slice.Length; i++)
                {
                    slice[i] = _history[startIdx + i];
                }
                sourceEntries = slice;
            }
        }

        _currentDisplayedEntries = sourceEntries;
        TxtHistoryMatchCount.Text = $"{sourceEntries.Count} / {_history.Count}";

        if (sourceEntries.Count == 0)
        {
            _renderedRowCount = 0;
            _lastActiveSearchRenderKey = null;
            TxtEmptyHint.Text = $"未找到匹配「{_searchQuery.Trim()}」的历史台词。";
            TxtEmptyHint.Visibility = Visibility.Visible;
            DialogueLinesList.ItemsSource = Array.Empty<DisguiseLineRow>();
            return;
        }

        long latestSeq = _history[^1].SequenceId;
        string? searchRenderKey = null;
        if (isActivelySearching)
        {
            searchRenderKey = BuildFilteredRenderKey(sourceEntries, latestSeq, isDark);
            if (string.Equals(searchRenderKey, _lastActiveSearchRenderKey, StringComparison.Ordinal) &&
                DialogueLinesList.ItemsSource is not null)
            {
                // Preserve exact virtualized ListBox viewport & scroll offset when filtered search results did not change!
                return;
            }
        }
        else
        {
            _lastActiveSearchRenderKey = null;
        }

        TxtEmptyHint.Visibility = Visibility.Collapsed;

        double primaryFontSize = _skin == DisguiseSkinKind.MinimalReader
            ? Math.Min(23.0, _fontSize + 1.0)
            : _fontSize;
        double secondaryFontSize = Math.Max(9.5, primaryFontSize - 1.0);
        double primaryLineHeight = Math.Round(primaryFontSize * _lineHeightMultiplier, 1);
        double secondaryLineHeight = Math.Round(secondaryFontSize * _lineHeightMultiplier, 1);

        var rows = new List<DisguiseLineRow>(sourceEntries.Count);

        for (int i = 0; i < sourceEntries.Count; i++)
        {
            var e = sourceEntries[i];
            bool isLatest = e.SequenceId == latestSeq;
            string speakerTag = string.IsNullOrWhiteSpace(e.Speaker) ? string.Empty : e.Speaker!;

            string mainText;
            string subText = string.Empty;
            switch (_translationMode)
            {
                case TranslationMode.TranslatedOnly:
                    mainText = !string.IsNullOrWhiteSpace(e.TranslatedText) ? e.TranslatedText! : e.OriginalText;
                    break;
                case TranslationMode.Bilingual:
                    mainText = !string.IsNullOrWhiteSpace(e.TranslatedText) ? e.TranslatedText! : e.OriginalText;
                    if (!string.IsNullOrWhiteSpace(e.TranslatedText))
                    {
                        subText = e.OriginalText;
                    }
                    break;
                default:
                    mainText = e.OriginalText;
                    break;
            }

            if (_translationMode != TranslationMode.OriginalOnly &&
                !string.IsNullOrWhiteSpace(e.ErrorNote) &&
                string.IsNullOrWhiteSpace(subText))
            {
                subText = $"[译文暂不可用: {e.ErrorNote}]";
            }

            string copyText = string.IsNullOrWhiteSpace(subText) ? mainText : $"{mainText}\n{subText}";

            if (_skin == DisguiseSkinKind.Terminal)
            {
                string timeStamp = e.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
                string prefix = string.IsNullOrEmpty(speakerTag) ? $"[{timeStamp} INF]" : $"[{timeStamp} {speakerTag}]";
                MediaBrush prefixBrush = !string.IsNullOrEmpty(speakerTag)
                    ? ResolveSpeakerBrush(speakerTag, isDark ? ResolvedTheme.Dark : ResolvedTheme.Light)
                    : (isLatest ? successBrush : mutedBrush);
                rows.Add(new DisguiseLineRow(
                    SequenceId: e.SequenceId,
                    Speaker: e.Speaker,
                    OriginalText: e.OriginalText,
                    TranslatedText: e.TranslatedText,
                    LinePrefix: prefix,
                    PrefixVisibility: Visibility.Visible,
                    PrimaryLine: mainText,
                    SecondaryLine: string.IsNullOrWhiteSpace(subText) ? string.Empty : $"// {subText}",
                    SecondaryVisibility: string.IsNullOrWhiteSpace(subText) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: MonoFont,
                    PrefixFontSize: secondaryFontSize,
                    PrimaryFontSize: primaryFontSize,
                    SecondaryFontSize: secondaryFontSize,
                    PrimaryLineHeight: primaryLineHeight,
                    SecondaryLineHeight: secondaryLineHeight,
                    PrimaryFontWeight: isLatest ? FontWeights.SemiBold : FontWeights.Normal,
                    PrefixBrush: prefixBrush,
                    PrimaryBrush: isLatest ? primaryBrush : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: isLatest ? subtleBorder : MediaBrushes.Transparent,
                    RowBorderThickness: isLatest ? new Thickness(1) : new Thickness(0),
                    RowCornerRadius: new CornerRadius(6)));
            }
            else if (_skin == DisguiseSkinKind.SpreadsheetLog)
            {
                string timeStamp = e.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
                string moduleCol = string.IsNullOrEmpty(speakerTag) ? "CORE" : speakerTag;
                string statusCol = e.FromCache ? "CACHE" : "SYNC";
                string prefix = $"{timeStamp} | {moduleCol} | {statusCol}";
                MediaBrush prefixBrush = !string.IsNullOrEmpty(speakerTag)
                    ? ResolveSpeakerBrush(speakerTag, isDark ? ResolvedTheme.Dark : ResolvedTheme.Light)
                    : (isLatest ? accentBrush : mutedBrush);

                rows.Add(new DisguiseLineRow(
                    SequenceId: e.SequenceId,
                    Speaker: e.Speaker,
                    OriginalText: e.OriginalText,
                    TranslatedText: e.TranslatedText,
                    LinePrefix: prefix,
                    PrefixVisibility: Visibility.Visible,
                    PrimaryLine: mainText,
                    SecondaryLine: string.IsNullOrWhiteSpace(subText) ? string.Empty : $"↳ {subText}",
                    SecondaryVisibility: string.IsNullOrWhiteSpace(subText) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: MonoFont,
                    PrefixFontSize: secondaryFontSize,
                    PrimaryFontSize: primaryFontSize,
                    SecondaryFontSize: secondaryFontSize,
                    PrimaryLineHeight: primaryLineHeight,
                    SecondaryLineHeight: secondaryLineHeight,
                    PrimaryFontWeight: isLatest ? FontWeights.SemiBold : FontWeights.Normal,
                    PrefixBrush: prefixBrush,
                    PrimaryBrush: isLatest ? primaryBrush : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: subtleBorder,
                    RowBorderThickness: isLatest ? new Thickness(1) : new Thickness(0, 0, 0, 1),
                    RowCornerRadius: isLatest ? new CornerRadius(6) : new CornerRadius(0)));
            }
            else if (_skin == DisguiseSkinKind.IdeComment)
            {
                string lineNum = $"{e.SequenceId,3}";
                string formattedMain = string.IsNullOrEmpty(speakerTag)
                    ? $"/// {mainText}"
                    : $"/// <param name=\"{speakerTag}\">{mainText}</param>";
                string formattedSub = string.IsNullOrWhiteSpace(subText) ? string.Empty : $"/* {subText} */";
                var commentColor = isDark ? DarkCommentBrush : LightCommentBrush;

                rows.Add(new DisguiseLineRow(
                    SequenceId: e.SequenceId,
                    Speaker: e.Speaker,
                    OriginalText: e.OriginalText,
                    TranslatedText: e.TranslatedText,
                    LinePrefix: lineNum,
                    PrefixVisibility: Visibility.Visible,
                    PrimaryLine: formattedMain,
                    SecondaryLine: formattedSub,
                    SecondaryVisibility: string.IsNullOrWhiteSpace(formattedSub) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: MonoFont,
                    PrefixFontSize: secondaryFontSize,
                    PrimaryFontSize: primaryFontSize,
                    SecondaryFontSize: secondaryFontSize,
                    PrimaryLineHeight: primaryLineHeight,
                    SecondaryLineHeight: secondaryLineHeight,
                    PrimaryFontWeight: FontWeights.Normal,
                    PrefixBrush: mutedBrush,
                    PrimaryBrush: isLatest ? commentColor : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: MediaBrushes.Transparent,
                    RowBorderThickness: new Thickness(0),
                    RowCornerRadius: new CornerRadius(6)));
            }
            else
            {
                MediaBrush speakerBrush = !string.IsNullOrEmpty(speakerTag)
                    ? ResolveSpeakerBrush(speakerTag, isDark ? ResolvedTheme.Dark : ResolvedTheme.Light)
                    : accentBrush;
                rows.Add(new DisguiseLineRow(
                    SequenceId: e.SequenceId,
                    Speaker: e.Speaker,
                    OriginalText: e.OriginalText,
                    TranslatedText: e.TranslatedText,
                    LinePrefix: speakerTag,
                    PrefixVisibility: string.IsNullOrEmpty(speakerTag) ? Visibility.Collapsed : Visibility.Visible,
                    PrimaryLine: mainText,
                    SecondaryLine: subText,
                    SecondaryVisibility: string.IsNullOrWhiteSpace(subText) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: UiFont,
                    PrefixFontSize: secondaryFontSize,
                    PrimaryFontSize: primaryFontSize,
                    SecondaryFontSize: secondaryFontSize,
                    PrimaryLineHeight: primaryLineHeight,
                    SecondaryLineHeight: secondaryLineHeight,
                    PrimaryFontWeight: isLatest ? FontWeights.SemiBold : FontWeights.Normal,
                    PrefixBrush: speakerBrush,
                    PrimaryBrush: isLatest ? primaryBrush : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: isLatest ? subtleBorder : MediaBrushes.Transparent,
                    RowBorderThickness: isLatest ? new Thickness(1) : new Thickness(0),
                    RowCornerRadius: new CornerRadius(6)));
            }
        }

        _renderedRowCount = rows.Count;
        ScrollViewer? scrollViewer = isActivelySearching ? FindVisualDescendant<ScrollViewer>(DialogueLinesList) : null;
        double savedVerticalOffset = scrollViewer?.VerticalOffset ?? 0;

        DialogueLinesList.ItemsSource = rows;
        _lastActiveSearchRenderKey = searchRenderKey;

        if (scrollViewer is not null && savedVerticalOffset > 0)
        {
            scrollViewer.ScrollToVerticalOffset(savedVerticalOffset);
        }
    }

    private string BuildFilteredRenderKey(IReadOnlyList<DialogueHistoryEntry> entries, long latestSeq, bool isDark)
    {
        var sb = new StringBuilder(entries.Count * 40);
        sb.Append(isDark ? 'D' : 'L')
          .Append('|').Append((int)_skin)
          .Append('|').Append((int)_translationMode)
          .Append('|').Append(_fontSize.ToString("F1"))
          .Append('|').Append(_lineHeightMultiplier.ToString("F2"));
        foreach (var e in entries)
        {
            sb.Append('\u001E')
              .Append(e.SequenceId)
              .Append('|').Append(e.SequenceId == latestSeq ? '1' : '0')
              .Append('|').Append(e.Speaker)
              .Append('|').Append(e.OriginalText)
              .Append('|').Append(e.TranslatedText)
              .Append('|').Append(e.ErrorNote);
        }
        return sb.ToString();
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void ScrollToLatest()
    {
        if (DialogueLinesList.Items.Count > 0)
        {
            DialogueLinesList.ScrollIntoView(DialogueLinesList.Items[^1]);
        }
    }

    private void ScrollToLatestDeferred()
    {
        ScrollToLatest();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (DialogueLinesList.Items.Count == 0) return;
            if (_isHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery)) return;
            DialogueLinesList.ScrollIntoView(DialogueLinesList.Items[^1]);
            var sv = FindVisualDescendant<ScrollViewer>(DialogueLinesList);
            sv?.ScrollToEnd();
        }));
    }

    private static (string Header, string Status) GetSkinDefaults(DisguiseSkinKind skin) =>
        skin switch
        {
            DisguiseSkinKind.IdeComment => ("DialoguePipeline.cs — ReadOnly (UTF-8)", "UTF-8 · Spaces: 4 · C#"),
            DisguiseSkinKind.MinimalReader => ("Notes — Reading Strip", "Synced · Plain Text"),
            DisguiseSkinKind.SpreadsheetLog => ("ops-metrics-2027.xlsx — Live Feed [Sync: OK]", "Sheet1 · Pivot: Active · AutoSave"),
            _ => ("dotnet watch — build output [0 warnings]", "build: passing · 0 warnings"),
        };

    private void OnHistoryToggleClick(object sender, RoutedEventArgs e)
    {
        SetHistoryDrawerOpen(!_isHistoryDrawerOpen);
        if (_isHistoryDrawerOpen)
        {
            TxtHistorySearch.Focus();
        }
    }

    private void OnHistorySearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchEvent) return;
        _searchQuery = TxtHistorySearch.Text ?? string.Empty;
        TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed;
        RebuildRows();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e) => SetSearchQuery(string.Empty);

    private void OnCopyAllHistoryClick(object sender, RoutedEventArgs e)
    {
        var exportSource = _isHistoryDrawerOpen ? _currentDisplayedEntries : _history;
        string text = BuildFormattedTranscript(includeTimestamps: true);
        if (string.IsNullOrWhiteSpace(text))
        {
            SetStatusBanner("当前没有可复制的历史台词");
            return;
        }
        try
        {
            WpfClipboard.SetText(text);
            SetStatusBanner($"已复制 {exportSource.Count} 条历史台词到剪贴板");
        }
        catch { }
    }

    private void OnExportHistoryClick(object sender, RoutedEventArgs e)
    {
        var exportSource = _isHistoryDrawerOpen ? _currentDisplayedEntries : _history;
        if (exportSource.Count == 0)
        {
            SetStatusBanner("当前没有可导出的历史台词");
            return;
        }

        using var dlg = new System.Windows.Forms.SaveFileDialog
        {
            Title = "导出 GhostGal 历史台词",
            Filter = "UTF-8 文本文件 (*.txt)|*.txt",
            DefaultExt = "txt",
            FileName = $"ghostgal-history-{DateTime.Now:yyyyMMdd-HHmm}.txt",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            ExportTranscriptToFile(dlg.FileName);
            SetStatusBanner($"已导出 {exportSource.Count} 条台词至 {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatusBanner($"导出失败: {PathSanitizer.SanitizeText(ex.Message)}", isError: true);
        }
    }

    private void OnExportMarkdownClick(object sender, RoutedEventArgs e)
    {
        var exportSource = _isHistoryDrawerOpen ? _currentDisplayedEntries : _history;
        if (exportSource.Count == 0)
        {
            SetStatusBanner("当前没有可导出的历史台词");
            return;
        }

        using var dlg = new System.Windows.Forms.SaveFileDialog
        {
            Title = "导出 GhostGal Markdown 历史表格",
            Filter = "Markdown 文件 (*.md)|*.md",
            DefaultExt = "md",
            FileName = $"ghostgal-history-{DateTime.Now:yyyyMMdd-HHmm}.md",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            ExportMarkdownTranscriptToFile(dlg.FileName);
            SetStatusBanner($"已导出 {exportSource.Count} 条 Markdown 记录至 {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatusBanner($"导出失败: {PathSanitizer.SanitizeText(ex.Message)}", isError: true);
        }
    }

    private void OnSurfaceMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerOverSurface = true;
        UpdateHeaderActionVisibility();
    }

    private void OnSurfaceMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerOverSurface = false;
        UpdateHeaderActionVisibility();
    }

    private void OnLineMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DisguiseLineRow row && !string.IsNullOrWhiteSpace(row.CopyText))
        {
            try
            {
                WpfClipboard.SetText(row.CopyText);
                SetStatusBanner("已复制选中台词");
            }
            catch { }
        }
    }

    private void OnLineContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _contextMenuRowSnapshot = sender is FrameworkElement fe ? fe.Tag as DisguiseLineRow : null;
    }

    private DisguiseLineRow? ResolveContextRow(object sender)
    {
        if (_contextMenuRowSnapshot is not null)
        {
            return _contextMenuRowSnapshot;
        }
        if (sender is System.Windows.Controls.MenuItem { Parent: System.Windows.Controls.ContextMenu { PlacementTarget: FrameworkElement fe } } &&
            fe.Tag is DisguiseLineRow row)
        {
            return row;
        }
        return null;
    }

    private void OnContextCopyRowClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row && !string.IsNullOrWhiteSpace(row.CopyText))
        {
            try { WpfClipboard.SetText(row.CopyText); SetStatusBanner("已复制本条台词"); } catch { }
        }
    }

    private void OnContextCopyOriginalClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row && !string.IsNullOrWhiteSpace(row.OriginalText))
        {
            try { WpfClipboard.SetText(row.OriginalText); SetStatusBanner("已复制原文"); } catch { }
        }
    }

    private void OnContextCopyTranslationClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row && !string.IsNullOrWhiteSpace(row.TranslatedText))
        {
            try { WpfClipboard.SetText(row.TranslatedText!); SetStatusBanner("已复制译文"); } catch { }
        }
        else
        {
            SetStatusBanner("该句暂无译文");
        }
    }

    private void OnContextRetranslateClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row)
        {
            SetStatusBanner("正在强制重译该句...");
            RetranslateRequested?.Invoke(row.SequenceId);
        }
    }

    private void OnContextAddSpeakerGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row && !string.IsNullOrWhiteSpace(row.Speaker))
        {
            AddGlossaryRequested?.Invoke(row.Speaker!, string.Empty);
        }
        else
        {
            SetStatusBanner("该句无角色名可添加");
        }
    }

    private void OnContextAddOriginalGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (ResolveContextRow(sender) is { } row && !string.IsNullOrWhiteSpace(row.OriginalText))
        {
            string source = row.OriginalText.Length <= 64 ? row.OriginalText : row.OriginalText[..64];
            AddGlossaryRequested?.Invoke(source, string.Empty);
        }
    }

    private void OnPeekClick(object sender, RoutedEventArgs e) => PeekRequested?.Invoke();
    private void OnAdvanceClick(object sender, RoutedEventArgs e) => AdvanceRequested?.Invoke();
    private void OnControlCenterClick(object sender, RoutedEventArgs e) => ControlCenterRequested?.Invoke();
    private void OnCycleSkinClick(object sender, RoutedEventArgs e) => TriggerCycleSkin();
    private void OnForceRescanClick(object sender, RoutedEventArgs e) => TriggerForceRescan();
}
