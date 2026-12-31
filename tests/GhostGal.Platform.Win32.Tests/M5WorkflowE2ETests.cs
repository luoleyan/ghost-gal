using System.Windows;
using System.Windows.Controls;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M5WorkflowE2ETests : IDisposable
{
    private readonly string _tempDir;

    public M5WorkflowE2ETests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M5E2E_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static Task RunOnStaAsync(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static async Task<T> RunOnStaWithDispatcherAsync<T>(Func<Task<T>> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    tcs.SetResult(await action());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
                finally
                {
                    disp.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                }
            });
            System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await tcs.Task;
    }

    [Fact]
    public async Task StealthTextView_AutoHideHeaderButtons_RespectsHoverAndDrawerOpen()
    {
        await RunOnStaAsync(() =>
        {
            var view = new StealthTextView();
            Assert.True(view.AreHeaderButtonsVisible);

            view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 12.5, 1.35, null, null, autoHideHeaderButtons: true);
            Assert.True(view.AutoHideHeaderButtons);
            Assert.False(view.AreHeaderButtonsVisible);

            // Opening the history drawer keeps header buttons visible so user can collapse it.
            view.SetHistoryDrawerOpen(true);
            Assert.True(view.AreHeaderButtonsVisible);

            view.SetHistoryDrawerOpen(false);
            Assert.False(view.AreHeaderButtonsVisible);

            // Turning auto-hide off restores permanent header buttons.
            view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 12.5, 1.35, null, null, autoHideHeaderButtons: false);
            Assert.True(view.AreHeaderButtonsVisible);

            // Verify DisguiseLineRow exposes full structured metadata for context menu actions.
            view.UpdateDialogue([
                new DialogueHistoryEntry(7, DateTimeOffset.UtcNow, "銀花", "おはよう", "早上好", false, 4, 15, null),
            ]);
            var items = view.FindName("DialogueLinesList") as System.Windows.Controls.ListBox;
            Assert.NotNull(items);
            var row = Assert.Single(items!.ItemsSource.Cast<DisguiseLineRow>());
            Assert.Equal(7, row.SequenceId);
            Assert.Equal("銀花", row.Speaker);
            Assert.Equal("おはよう", row.OriginalText);
            Assert.Equal("早上好", row.TranslatedText);
        });
    }

    [Fact]
    public async Task Coordinator_ProfileImportExportDuplicateDelete_AndSanitizedDiagnostics_WorkEndToEnd()
    {
        string journal = Path.Combine(_tempDir, "active-session.json");
        string profiles = Path.Combine(_tempDir, "profiles.json");
        string settings = Path.Combine(_tempDir, "settings.json");

        await RunOnStaWithDispatcherAsync(async () =>
        {
            var secrets = new MemorySecretStore();
            secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, "sk-ultra-secret-m5-token");

            using var coordinator = new AppLifecycleCoordinator(
                journalPath: journal,
                profileStorePath: profiles,
                settingsStorePath: settings,
                secretStore: secrets);

            var p = GameProfile.CreateDefault("hash-ginka", "ginka.exe", GameEnginePreset.Unity) with
            {
                DialogueRoi = new NormalizedRect(0.1, 0.72, 0.8, 0.22),
                SpeakerRoi = new NormalizedRect(0.12, 0.65, 0.2, 0.06),
                Glossary = new Dictionary<string, string> { ["銀花"] = "银花" },
                StealthAutoHideButtons = true,
                OcrPreprocessMode = OcrPreprocessMode.AutoInvert,
            };
            coordinator.ProfileStore.UpsertAndSave(p);

            string exportedJson = coordinator.ExportProfilesJson([]);
            Assert.DoesNotContain("sk-ultra-secret-m5-token", exportedJson);

            var dup = coordinator.DuplicateProfile("hash-ginka", "other.exe");
            Assert.NotNull(dup);
            Assert.Equal("other.exe", dup!.ExeFileName);
            Assert.True(coordinator.DeleteProfile(dup.ProfileKey));

            // Re-import into a clean store and verify round-trip.
            string profiles2 = Path.Combine(_tempDir, "profiles2.json");
            using var coord2 = new AppLifecycleCoordinator(
                journalPath: Path.Combine(_tempDir, "j2.json"),
                profileStorePath: profiles2,
                settingsStorePath: Path.Combine(_tempDir, "s2.json"),
                secretStore: secrets);
            int imported = coord2.ImportProfilesJson(exportedJson);
            Assert.Equal(1, imported);
            var loaded = Assert.Single(coord2.ProfileStore.LoadAll(out _));
            Assert.Equal("银花", loaded.Glossary!["銀花"]);
            Assert.Equal(OcrPreprocessMode.AutoInvert, loaded.OcrPreprocessMode);
            Assert.True(loaded.StealthAutoHideButtons);

            // Sanitized diagnostic bundle must scrub secrets & Windows paths.
            coordinator.Log.Add("Warn", @"Path C:\Users\PrivateUser\game.exe failed with sk-ultra-secret-m5-token");
            string bundle = coordinator.BuildSanitizedDiagnosticBundle();
            Assert.Contains("GhostGal Diagnostic Bundle", bundle);
            Assert.DoesNotContain(@"C:\Users\PrivateUser", bundle);
            Assert.DoesNotContain("sk-ultra-secret-m5-token", bundle);

            // ControlCenterWindow instantiates cleanly with all M5 controls present.
            var cc = new ControlCenterWindow(coordinator);
            Assert.NotNull(cc.FindName("TxtGlossarySource"));
            Assert.NotNull(cc.FindName("SavedProfilesList"));
            Assert.NotNull(cc.FindName("ChkStealthAutoHideButtons"));
            Assert.NotNull(cc.FindName("RadPreBinarize"));
            Assert.NotNull(cc.FindName("CmbFallbackProvider"));
            Assert.NotNull(cc.FindName("BtnTestTranslation"));
            Assert.NotNull(cc.FindName("BtnExportDiagnostics"));
            cc.Close();

            await Task.CompletedTask;
            return true;
        });
    }

    [Fact]
    public async Task Coordinator_ForceRetranslateEntry_BypassesCacheAndUpdatesRing()
    {
        int calls = 0;
        var backend = new DelegateBackend((req, _) =>
        {
            int n = Interlocked.Increment(ref calls);
            return Task.FromResult($"译文#{n}:{req.SourceText}");
        });

        await RunOnStaWithDispatcherAsync(async () =>
        {
            using var coordinator = new AppLifecycleCoordinator(
                journalPath: Path.Combine(_tempDir, "j-rt.json"),
                profileStorePath: Path.Combine(_tempDir, "p-rt.json"),
                settingsStorePath: Path.Combine(_tempDir, "s-rt.json"),
                secretStore: new MemorySecretStore(),
                translationBackendOverride: backend);

            var entry = coordinator.DialogueHistory.UpsertLatest(
                new StabilizedDialogue("こんにちは", "銀花", false, 100),
                translatedText: "旧译文",
                fromCache: true,
                ocrMs: 5,
                translateMs: 0,
                errorNote: null);

            var tcs = new TaskCompletionSource<DialogueHistoryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
            coordinator.DialogueUpdated += updated =>
            {
                if (updated.SequenceId == entry.SequenceId && updated.TranslatedText?.StartsWith("译文#") == true)
                {
                    tcs.TrySetResult(updated);
                }
            };

            Assert.True(coordinator.ForceRetranslateEntry(entry.SequenceId));
            var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("译文#1:こんにちは", result.TranslatedText);
            Assert.Equal(1, calls);

            // Second forced retranslate must bypass cache and hit backend again.
            var tcs2 = new TaskCompletionSource<DialogueHistoryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
            coordinator.DialogueUpdated += updated =>
            {
                if (updated.SequenceId == entry.SequenceId && updated.TranslatedText?.StartsWith("译文#2:") == true)
                {
                    tcs2.TrySetResult(updated);
                }
            };
            Assert.True(coordinator.ForceRetranslateEntry(entry.SequenceId));
            var result2 = await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("译文#2:こんにちは", result2.TranslatedText);
            Assert.Equal(2, calls);
            return true;
        });
    }

    [Fact]
    public async Task StealthTextView_LiveThemeSwitch_UpdatesStatusBannerContrast_AndControlCenterSwitchesFallbackDefaults()
    {
        await RunOnStaWithDispatcherAsync(async () =>
        {
            ThemeManager.Instance.SetMode(GhostGal.Core.Theming.AppThemeMode.Dark);
            var view = new StealthTextView();
            view.SetStatusBanner("WinRT-OCR [ja] 5ms");
            var statusLeft = (TextBlock)view.FindName("TxtStatusLeft")!;
            var darkBrush = (System.Windows.Media.SolidColorBrush)statusLeft.Foreground;

            ThemeManager.Instance.SetMode(GhostGal.Core.Theming.AppThemeMode.Light);
            view.ApplyTheme();
            var lightBrush = (System.Windows.Media.SolidColorBrush)statusLeft.Foreground;
            Assert.NotEqual(darkBrush.Color, lightBrush.Color);
            // Light theme secondary text must be dark & high-contrast (luminance < 0.35), never stale pale grey!
            double lightLuma = (0.299 * lightBrush.Color.R + 0.587 * lightBrush.Color.G + 0.114 * lightBrush.Color.B) / 255.0;
            Assert.True(lightLuma < 0.35, $"Expected dark high-contrast text on Light theme, got luma={lightLuma:F2} ({lightBrush.Color})");

            // ControlCenterWindow fallback provider switch updates BOTH endpoint and model symmetrically.
            using var coordinator = new AppLifecycleCoordinator(
                journalPath: Path.Combine(_tempDir, "j-fb.json"),
                profileStorePath: Path.Combine(_tempDir, "p-fb.json"),
                settingsStorePath: Path.Combine(_tempDir, "s-fb.json"),
                secretStore: new MemorySecretStore());
            var cc = new ControlCenterWindow(coordinator);
            var cmb = (System.Windows.Controls.ComboBox)cc.FindName("CmbFallbackProvider")!;
            var fbUrl = (System.Windows.Controls.TextBox)cc.FindName("TxtFallbackEndpointUrl")!;
            var fbModel = (System.Windows.Controls.TextBox)cc.FindName("TxtFallbackModelId")!;

            cmb.SelectedIndex = 1; // OpenAiCompatible
            Assert.Contains("openai.com", fbUrl.Text);
            Assert.Equal("gpt-4o-mini", fbModel.Text);

            cmb.SelectedIndex = 3; // Ollama
            Assert.Contains("11434", fbUrl.Text);
            Assert.Equal("qwen2.5:7b", fbModel.Text);

            cmb.SelectedIndex = 2; // DeepL
            Assert.Contains("deepl.com", fbUrl.Text);
            Assert.Equal("deepl-v2", fbModel.Text);

            cc.Close();
            ThemeManager.Instance.SetMode(GhostGal.Core.Theming.AppThemeMode.Dark);
            await Task.CompletedTask;
            return true;
        });
    }

    private sealed class DelegateBackend(Func<TranslationRequest, CancellationToken, Task<string>> fn) : ITranslationBackend
    {
        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct) => fn(request, ct);
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public void SetSecret(string key, string? plaintext)
        {
            if (string.IsNullOrEmpty(plaintext)) _map.Remove(key);
            else _map[key] = plaintext;
        }
        public string? GetSecret(string key) => _map.TryGetValue(key, out var v) ? v : null;
        public bool HasSecret(string key) => _map.ContainsKey(key);
    }
}
