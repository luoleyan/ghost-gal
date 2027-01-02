using System.IO;
using System.Windows;
using System.Windows.Media;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M6UiIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public M6UiIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M6Ui_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(20000), "STA UI test timed out.");
        if (captured is not null) throw captured;
    }

    [Fact]
    public void StealthTextView_SupportsSpreadsheetLogSkinSpeakerColorsMarkdownExportAndM6Events()
    {
        RunOnSta(() =>
        {
            ThemeManager.Instance.SetMode(AppThemeMode.Dark);
            var view = new StealthTextView();
            bool skinCycled = false;
            bool rescanFired = false;
            view.CycleSkinRequested += () => skinCycled = true;
            view.ForceRescanRequested += () => rescanFired = true;

            var entries = new[]
            {
                new DialogueHistoryEntry(1, DateTimeOffset.UtcNow, "銀花", "おはよう | 朝だ", "早上好 | 天亮了", false, 4, 80, null),
                new DialogueHistoryEntry(2, DateTimeOffset.UtcNow, "ショコラ", "にゃん！", "喵！", true, 5, 0, null),
            };

            view.SetTranslationMode(TranslationMode.Bilingual);
            view.ApplyDisguiseAppearance(DisguiseSkinKind.SpreadsheetLog, 12.5, 1.35, null, null);
            view.UpdateDialogue(entries);

            Assert.Equal(DisguiseSkinKind.SpreadsheetLog, view.ActiveSkin);
            Assert.Contains(".xlsx", view.EffectiveHeaderTitle, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, view.RenderedRowCount);

            var rows = view.GetRenderedRowsSnapshot();
            Assert.Equal(2, rows.Count);
            Assert.Contains("銀花", rows[0].LinePrefix);

            // Switch to Light theme: speaker prefix brush must stay dark/high-contrast (luminance <= 0.30).
            ThemeManager.Instance.SetMode(AppThemeMode.Light);
            view.ApplyTheme();
            var lightRows = view.GetRenderedRowsSnapshot();
            var lightBrush = Assert.IsType<SolidColorBrush>(lightRows[0].PrefixBrush);
            double lightLum = ThemeAccentMath.RelativeLuminance(lightBrush.Color.R, lightBrush.Color.G, lightBrush.Color.B);
            Assert.True(lightLum <= 0.30, $"Expected dark speaker prefix on Light theme, got lum={lightLum:F3}");

            string mdPath = Path.Combine(_tempDir, "history.md");
            view.ExportMarkdownTranscriptToFile(mdPath);
            string md = File.ReadAllText(mdPath);
            Assert.Contains("# GhostGal Dialogue Transcript", md);
            Assert.Contains(@"早上好 \| 天亮了", md);

            view.TriggerCycleSkin();
            view.TriggerForceRescan();
            Assert.True(skinCycled);
            Assert.True(rescanFired);
        });
    }

    [Fact]
    public void TargetPickerAndControlCenter_RenderM6ControlsAndGateQuickReconnectOnUnresolvedJournal()
    {
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");

        RunOnSta(() =>
        {
            ThemeManager.Instance.SetMode(AppThemeMode.Dark);
            using var host = new NativeOverlayWindowHost(80, 80, 480, 320);
            using var coord = new AppLifecycleCoordinator(
                journalPath: jp,
                profileStorePath: pp,
                settingsStorePath: sp,
                translationCacheDir: cd);

            // Pre-seed a saved profile and unresolved journal -> QuickReconnect banner must stay collapsed!
            coord.ProfileStore.UpsertAndSave(GameProfile.CreateDefault("saved_cs2", "NEKOPARAvol3.exe", GameEnginePreset.CatSystem2));
            File.WriteAllText(jp, "{}");

            var picker = new TargetPickerWindow(coord, host);
            try
            {
                Assert.False(picker.IsQuickReconnectVisible);
                var row = TargetPickerWindow.BuildCandidateRowForDisplay(
                    new CandidateWindowInfo(100, 500, "NEKOPARAvol3.exe", "NEKOPARA Vol.3", "CoreSystem2", "", 144, false),
                    hasSavedProfile: true,
                    isLastAttached: false,
                    picker.Resources);
                Assert.Equal("已配置", row.SavedProfileBadge);
                Assert.Equal("CatSystem2", row.EngineBadge);
            }
            finally
            {
                picker.Close();
            }

            File.Delete(jp);

            var cc = new ControlCenterWindow(coord);
            try
            {
                Assert.NotNull(cc.FindName("SliderDimming"));
                Assert.NotNull(cc.FindName("SliderPrivacyBlur"));
                Assert.NotNull(cc.FindName("SliderTargetVolume"));
                Assert.NotNull(cc.FindName("RadSkinSpreadsheet"));
                Assert.NotNull(cc.FindName("ChkStripOcrSymbols"));
                Assert.NotNull(cc.FindName("TxtOcrNoiseTerms"));
                var txtCache = Assert.IsType<System.Windows.Controls.TextBlock>(cc.FindName("TxtCacheStats"));
                Assert.Contains("0 条", txtCache.Text);
            }
            finally
            {
                cc.Close();
            }
        });
    }
}
