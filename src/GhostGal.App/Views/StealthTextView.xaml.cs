using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GhostGal.App.Theming;
using GhostGal.Core.Ocr;
using GhostGal.Core.Theming;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaFontFamily = System.Windows.Media.FontFamily;
using WpfClipboard = System.Windows.Clipboard;

namespace GhostGal.App.Views;

public sealed record DisguiseLineRow(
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
    FontWeight PrimaryFontWeight,
    MediaBrush PrefixBrush,
    MediaBrush PrimaryBrush,
    MediaBrush SecondaryBrush,
    MediaBrush RowBackground,
    MediaBrush RowBorderBrush,
    Thickness RowBorderThickness);

/// <summary>
/// Three zero-idle-CPU office disguise skins (Terminal Build Log, IDE Code Comment, Minimal Reader Strip)
/// hosted as Child 3 WPF HwndSource inside NativeOverlayWindowHost.
/// </summary>
public partial class StealthTextView : System.Windows.Controls.UserControl
{
    private static readonly MediaFontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    private static readonly MediaFontFamily UiFont = new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    private static readonly SolidColorBrush DarkCommentBrush = CreateFrozenBrush(0x6A, 0x99, 0x55);
    private static readonly SolidColorBrush LightCommentBrush = CreateFrozenBrush(0x00, 0x80, 0x00);

    private DisguiseSkinKind _skin = DisguiseSkinKind.Terminal;
    private TranslationMode _translationMode = TranslationMode.OriginalOnly;
    private IReadOnlyList<DialogueHistoryEntry> _history = [];
    private long _lastRenderedSequenceId;

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public event Action? PeekRequested;
    public event Action? AdvanceRequested;
    public event Action? ControlCenterRequested;

    public DisguiseSkinKind ActiveSkin => _skin;

    public StealthTextView()
    {
        InitializeComponent();
        ApplyTheme();
        ApplySkin(_skin);
    }

    public void ApplyTheme()
    {
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: false);
        RebuildRows();
    }

    public void ApplySkin(DisguiseSkinKind skin)
    {
        _skin = skin;
        switch (skin)
        {
            case DisguiseSkinKind.IdeComment:
                TxtSkinHeader.Text = "DialoguePipeline.cs — ReadOnly (UTF-8)";
                TxtStatusRight.Text = "UTF-8 · Spaces: 4 · C#";
                break;
            case DisguiseSkinKind.MinimalReader:
                TxtSkinHeader.Text = "Notes — Reading Strip";
                TxtStatusRight.Text = "Synced · Plain Text";
                break;
            default:
                TxtSkinHeader.Text = "dotnet watch — build output [0 warnings]";
                TxtStatusRight.Text = "build: passing · 0 warnings";
                break;
        }
        RebuildRows();
    }

    public void SetTranslationMode(TranslationMode mode)
    {
        _translationMode = mode;
        RebuildRows();
    }

    public void UpdateDialogue(IReadOnlyList<DialogueHistoryEntry> history)
    {
        _history = history;
        long latestSeq = history.Count > 0 ? history[^1].SequenceId : 0;
        bool isNewLine = latestSeq > 0 && latestSeq != _lastRenderedSequenceId;
        _lastRenderedSequenceId = latestSeq;

        RebuildRows();
        HistoryScroll.ScrollToEnd();
        if (isNewLine)
        {
            MotionHelper.AnimateDouble(DialogueLinesControl, OpacityProperty, 1.0, 140, from: 0.55);
        }
    }

    public void SetStatusBanner(string? status, bool isError = false)
    {
        TxtStatusLeft.Text = string.IsNullOrWhiteSpace(status) ? "Ready" : status;
        TxtStatusLeft.Foreground = (MediaBrush)Resources[isError ? "WarningSubtleTextBrush" : "TextSecondaryBrush"];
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
            TxtEmptyHint.Visibility = Visibility.Visible;
            DialogueLinesControl.ItemsSource = Array.Empty<DisguiseLineRow>();
            return;
        }

        TxtEmptyHint.Visibility = Visibility.Collapsed;

        // Keep last 40 lines rendered in visual tree so layout stays instant and low-memory.
        int startIdx = Math.Max(0, _history.Count - 40);
        var rows = new List<DisguiseLineRow>(_history.Count - startIdx);

        for (int i = startIdx; i < _history.Count; i++)
        {
            var e = _history[i];
            bool isLatest = i == _history.Count - 1;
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
                rows.Add(new DisguiseLineRow(
                    LinePrefix: prefix,
                    PrefixVisibility: Visibility.Visible,
                    PrimaryLine: mainText,
                    SecondaryLine: string.IsNullOrWhiteSpace(subText) ? string.Empty : $"// {subText}",
                    SecondaryVisibility: string.IsNullOrWhiteSpace(subText) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: MonoFont,
                    PrefixFontSize: 11.5,
                    PrimaryFontSize: 12.5,
                    SecondaryFontSize: 11.5,
                    PrimaryFontWeight: isLatest ? FontWeights.SemiBold : FontWeights.Normal,
                    PrefixBrush: isLatest ? successBrush : mutedBrush,
                    PrimaryBrush: isLatest ? primaryBrush : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: isLatest ? subtleBorder : MediaBrushes.Transparent,
                    RowBorderThickness: isLatest ? new Thickness(1) : new Thickness(0)));
            }
            else if (_skin == DisguiseSkinKind.IdeComment)
            {
                string lineNum = $"{i + 1,3}";
                string formattedMain = string.IsNullOrEmpty(speakerTag)
                    ? $"/// {mainText}"
                    : $"/// <param name=\"{speakerTag}\">{mainText}</param>";
                string formattedSub = string.IsNullOrWhiteSpace(subText) ? string.Empty : $"/* {subText} */";
                var commentColor = isDark ? DarkCommentBrush : LightCommentBrush;

                rows.Add(new DisguiseLineRow(
                    LinePrefix: lineNum,
                    PrefixVisibility: Visibility.Visible,
                    PrimaryLine: formattedMain,
                    SecondaryLine: formattedSub,
                    SecondaryVisibility: string.IsNullOrWhiteSpace(formattedSub) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: MonoFont,
                    PrefixFontSize: 11.5,
                    PrimaryFontSize: 12.5,
                    SecondaryFontSize: 11.5,
                    PrimaryFontWeight: FontWeights.Normal,
                    PrefixBrush: mutedBrush,
                    PrimaryBrush: isLatest ? commentColor : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: MediaBrushes.Transparent,
                    RowBorderThickness: new Thickness(0)));
            }
            else
            {
                // MinimalReader
                rows.Add(new DisguiseLineRow(
                    LinePrefix: speakerTag,
                    PrefixVisibility: string.IsNullOrEmpty(speakerTag) ? Visibility.Collapsed : Visibility.Visible,
                    PrimaryLine: mainText,
                    SecondaryLine: subText,
                    SecondaryVisibility: string.IsNullOrWhiteSpace(subText) ? Visibility.Collapsed : Visibility.Visible,
                    CopyText: copyText,
                    ContentFontFamily: UiFont,
                    PrefixFontSize: 12,
                    PrimaryFontSize: 13.5,
                    SecondaryFontSize: 12,
                    PrimaryFontWeight: isLatest ? FontWeights.SemiBold : FontWeights.Normal,
                    PrefixBrush: accentBrush,
                    PrimaryBrush: isLatest ? primaryBrush : secondaryBrush,
                    SecondaryBrush: mutedBrush,
                    RowBackground: isLatest ? cardBrush : MediaBrushes.Transparent,
                    RowBorderBrush: isLatest ? subtleBorder : MediaBrushes.Transparent,
                    RowBorderThickness: isLatest ? new Thickness(1) : new Thickness(0)));
            }
        }

        DialogueLinesControl.ItemsSource = rows;
    }

    private void OnLineMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string text && !string.IsNullOrWhiteSpace(text))
        {
            try
            {
                WpfClipboard.SetText(text);
                SetStatusBanner("已复制选中台词");
            }
            catch { }
        }
    }

    private void OnPeekClick(object sender, RoutedEventArgs e) => PeekRequested?.Invoke();
    private void OnAdvanceClick(object sender, RoutedEventArgs e) => AdvanceRequested?.Invoke();
    private void OnControlCenterClick(object sender, RoutedEventArgs e) => ControlCenterRequested?.Invoke();
}
