using System.Windows;
using System.Windows.Controls;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.Core.Recovery;
using GhostGal.Platform.Win32;

namespace GhostGal.App.Views;

public sealed record CandidateDisplayRow(
    CandidateWindowInfo Raw,
    string ProcessName,
    string Title,
    uint WindowDpi,
    string AccessStatusLabel);

public partial class TargetPickerWindow : Window
{
    private readonly AppLifecycleCoordinator _coordinator;
    private readonly NativeOverlayWindowHost _overlayHost;

    public TargetPickerWindow(AppLifecycleCoordinator coordinator, NativeOverlayWindowHost overlayHost)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _overlayHost = overlayHost;
        RefreshAll();
    }

    public void RefreshAll()
    {
        UpdateJournalBanner();
        RefreshCandidateList();
        UpdateAttachButtonState();
    }

    private void UpdateJournalBanner()
    {
        bool unresolved = _coordinator.HasUnresolvedJournal();
        JournalBanner.Visibility = unresolved ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshCandidateList()
    {
        var candidates = TargetWindowInspector.EnumerateCandidateWindows(_overlayHost.TopHwnd);
        var rows = candidates
            .OrderBy(c => c.IsElevatedOrInaccessible)
            .ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(c => new CandidateDisplayRow(
                Raw: c,
                ProcessName: c.ProcessName,
                Title: c.Title,
                WindowDpi: c.WindowDpi,
                AccessStatusLabel: c.IsElevatedOrInaccessible ? "⚠ 管理员权限 (UIPI 受限)" : "可附着"))
            .ToList();

        ListCandidates.ItemsSource = rows;
        TxtFooterStatus.Text = $"已发现 {rows.Count} 个可见候选窗口。";
    }

    private void UpdateAttachButtonState()
    {
        bool hasUnresolved = _coordinator.HasUnresolvedJournal();
        var selected = ListCandidates.SelectedItem as CandidateDisplayRow;

        if (hasUnresolved)
        {
            BtnAttach.IsEnabled = false;
            return;
        }

        if (selected is null)
        {
            BtnAttach.IsEnabled = false;
            return;
        }

        if (selected.Raw.IsElevatedOrInaccessible)
        {
            BtnAttach.IsEnabled = false;
            TxtFooterStatus.Text = $"无法附着 {selected.ProcessName}：目标处于管理员权限 (UIPI)，请取消管理员启动或同步提权。";
            return;
        }

        BtnAttach.IsEnabled = true;
        TxtFooterStatus.Text = $"已选中：{selected.ProcessName} (DPI {selected.WindowDpi})";
    }

    private StowStrategy SelectedStrategy()
    {
        if (CmbStrategy.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<StowStrategy>(item.Tag?.ToString(), out var parsed))
        {
            return parsed;
        }
        return RecoveryDefaults.DefaultStowStrategy;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshAll();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateAttachButtonState();

    private void OnRecoverJournalClick(object sender, RoutedEventArgs e)
    {
        var report = _coordinator.RecoverFromJournal();
        TxtJournalStatus.Text = report.Summary;
        TxtFooterStatus.Text = report.Summary;
        UpdateJournalBanner();
        UpdateAttachButtonState();
    }

    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (ListCandidates.SelectedItem is not CandidateDisplayRow row) return;

        var result = _coordinator.Attach(row.Raw, SelectedStrategy(), _overlayHost);
        if (!result.Succeeded)
        {
            TxtFooterStatus.Text = result.ErrorMessage ?? "附着失败。";
            UpdateJournalBanner();
            UpdateAttachButtonState();
            return;
        }

        if (ChkExcludeCapture.IsChecked == true)
        {
            var (ok, err) = _overlayHost.SetExcludeFromCapture(true);
            if (!ok)
            {
                _coordinator.SetWarning("wda", $"防录屏 API 返回失败 (Win32 err {err})");
            }
            else
            {
                _coordinator.ClearWarning("wda");
            }
        }
        else
        {
            _overlayHost.SetExcludeFromCapture(false);
            _coordinator.ClearWarning("wda");
        }

        Hide();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
