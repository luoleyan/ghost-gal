using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class ProfileAndSettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public ProfileAndSettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"GhostGal_ProfileTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public void ProfileKeyHelper_MatchesNormalizedPathHashAndFallsBackToExeFileName()
    {
        string hashA = ProfileKeyHelper.ComputeExeHash(@"D:\Games\MyGal\Game.exe");
        string hashB = ProfileKeyHelper.ComputeExeHash(@"d:\games\mygal\game.exe");
        Assert.Equal(64, hashA.Length);
        Assert.Equal(hashA, hashB);
        Assert.Equal(hashA, hashA.ToLowerInvariant());

        string path = Path.Combine(_tempDir, "profiles.json");
        var store = new ProfileStore(path);
        var saved = GameProfile.CreateDefault(hashA, "Game.exe") with
        {
            StowStrategy = StowStrategy.OffscreenAndHideTaskbar,
            DesaturationAmount = 0.45f,
        };
        store.UpsertAndSave(saved);

        var reloaded = new ProfileStore(path);
        var byPath = reloaded.FindMatch(@"D:\GAMES\MYGAL\GAME.EXE", "Game.exe");
        Assert.NotNull(byPath);
        Assert.Equal(hashA, byPath!.ProfileKey);
        Assert.Equal(StowStrategy.OffscreenAndHideTaskbar, byPath.StowStrategy);

        // Moved installation directory falls back to ExeFileName match.
        var byExeFallback = reloaded.FindMatch(@"E:\Moved\Game.exe", "game.exe");
        Assert.NotNull(byExeFallback);
        Assert.Equal(hashA, byExeFallback!.ProfileKey);
    }

    [Fact]
    public void ProfileStore_RoundTripsAtomicSave_WithModeBoundsRoiAndActionBindings()
    {
        string path = Path.Combine(_tempDir, "profiles.json");
        var store = new ProfileStore(path);

        string key = ProfileKeyHelper.ComputeExeHash(@"C:\Games\Sample\sample.exe");
        var profile = GameProfile.CreateDefault(key, "sample.exe", GameEnginePreset.KirikiriArtemis) with
        {
            DialogueRoi = new NormalizedRect(0.08, 0.72, 0.84, 0.24),
            SpeakerRoi = new NormalizedRect(0.08, 0.65, 0.25, 0.06),
            ModeBounds = new Dictionary<OverlayViewMode, PixelRect>
            {
                [OverlayViewMode.FullVisual] = new PixelRect(120, 80, 760, 440),
                [OverlayViewMode.CroppedStrip] = new PixelRect(200, 760, 900, 920),
            },
            DesaturationAmount = 1.5f, // should clamp cleanly on normalize/load
            ExcludeFromCapture = true,
            BossKeyHideTargetWindow = false,
            NormalAlpha = 210,
            DodgedAlpha = 40,
        };

        store.UpsertAndSave(profile);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        var reloaded = new ProfileStore(path);
        var loadedList = reloaded.LoadAll(out string? warning);
        Assert.Null(warning);
        var loaded = Assert.Single(loadedList);
        Assert.Equal(new NormalizedRect(0.08, 0.72, 0.84, 0.24), loaded.DialogueRoi);
        Assert.Equal(new NormalizedRect(0.08, 0.65, 0.25, 0.06), loaded.SpeakerRoi);
        Assert.Equal(new PixelRect(120, 80, 760, 440), loaded.ModeBounds[OverlayViewMode.FullVisual]);
        Assert.Equal(new PixelRect(200, 760, 900, 920), loaded.ModeBounds[OverlayViewMode.CroppedStrip]);
        Assert.Equal(1.0f, loaded.DesaturationAmount);
        Assert.Equal(InputForwardStrategy.PostMessageOnly, loaded.InputStrategy);
        Assert.True(loaded.ExcludeFromCapture);
        Assert.False(loaded.BossKeyHideTargetWindow);

        foreach (GameEnginePreset preset in Enum.GetValues<GameEnginePreset>())
        {
            var bindings = GameEnginePresets.BuildBindings(preset);
            Assert.True(bindings.ContainsKey(GameActionType.Next));
            Assert.True(bindings.ContainsKey(GameActionType.BacklogUp));
            Assert.True(bindings.ContainsKey(GameActionType.BacklogDown));
            Assert.True(bindings.ContainsKey(GameActionType.BossPauseKey));
        }

        // Delete persists cleanly.
        Assert.True(reloaded.Delete(key));
        Assert.Empty(new ProfileStore(path).LoadAll(out _));
    }

    [Fact]
    public void CorruptProfileOrSettingsJson_BacksUpAndFallsBackWithoutThrowing()
    {
        string profilePath = Path.Combine(_tempDir, "profiles.json");
        File.WriteAllText(profilePath, "{ bad json");

        var profileStore = new ProfileStore(profilePath);
        var profiles = profileStore.LoadAll(out string? profileWarning);
        Assert.Empty(profiles);
        Assert.False(string.IsNullOrWhiteSpace(profileWarning));
        Assert.NotEmpty(Directory.GetFiles(_tempDir, "profiles.json.corrupt.*"));

        string settingsPath = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(settingsPath, "{ bad");

        var settingsStore = new AppSettingsStore(settingsPath);
        var settings = settingsStore.Load(out string? settingsWarning);
        Assert.False(string.IsNullOrWhiteSpace(settingsWarning));
        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
        Assert.Equal(HotkeyPresetKind.DefaultSafe, settings.ActiveHotkeyPreset);
        Assert.NotEmpty(Directory.GetFiles(_tempDir, "settings.json.corrupt.*"));

        // Schema-empty JSON object `{}` also falls back cleanly with defaults.
        string emptySettingsPath = Path.Combine(_tempDir, "empty-settings.json");
        File.WriteAllText(emptySettingsPath, "{}");
        var emptySettingsStore = new AppSettingsStore(emptySettingsPath);
        var emptyLoaded = emptySettingsStore.Load(out string? emptyWarning);
        Assert.False(string.IsNullOrWhiteSpace(emptyWarning));
        Assert.Equal(1, emptyLoaded.SchemaVersion);
        Assert.Equal(HotkeyPresetKind.DefaultSafe, emptyLoaded.ActiveHotkeyPreset);

        // Clean save & reload round-trip.
        var custom = emptyLoaded with { ThemeMode = AppThemeMode.Dark, ActiveHotkeyPreset = HotkeyPresetKind.Numpad };
        settingsStore.Save(custom);
        var reloadedSettings = settingsStore.Load(out string? cleanWarning);
        Assert.Null(cleanWarning);
        Assert.Equal(AppThemeMode.Dark, reloadedSettings.ThemeMode);
        Assert.Equal(HotkeyPresetKind.Numpad, reloadedSettings.ActiveHotkeyPreset);
    }

    [Fact]
    public void CorruptProfileOrSettingsJson_BacksUpOnceAcrossRepeatedFindMatch_AndRejectsFutureSchemaVersion()
    {
        string profilePath = Path.Combine(_tempDir, "profiles-once.json");
        File.WriteAllText(profilePath, "{ corrupt");

        var store = new ProfileStore(profilePath);
        for (int i = 0; i < 5; i++)
        {
            Assert.Null(store.FindMatch($@"C:\Games\Game{i}\game.exe", $"game{i}.exe"));
        }

        // Moving corrupt file aside guarantees exactly ONE backup across repeated FindMatch calls.
        Assert.Single(Directory.GetFiles(_tempDir, "profiles-once.json.corrupt.*"));

        // Future SchemaVersion (> CurrentSchemaVersion) must warn & back up rather than silently downgrade.
        File.WriteAllText(profilePath, """{"SchemaVersion": 99, "Profiles": []}""");
        var futureProfiles = store.LoadAll(out string? futureWarn);
        Assert.Empty(futureProfiles);
        Assert.False(string.IsNullOrWhiteSpace(futureWarn));
        Assert.Equal(2, Directory.GetFiles(_tempDir, "profiles-once.json.corrupt.*").Length);

        string settingsPath = Path.Combine(_tempDir, "settings-future.json");
        File.WriteAllText(settingsPath, """{"SchemaVersion": 99, "ThemeMode": "Dark"}""");
        var settingsStore = new AppSettingsStore(settingsPath);
        var futureSettings = settingsStore.Load(out string? futureSettingsWarn);
        Assert.False(string.IsNullOrWhiteSpace(futureSettingsWarn));
        Assert.Equal(AppSettings.CurrentSchemaVersion, futureSettings.SchemaVersion);
        Assert.Single(Directory.GetFiles(_tempDir, "settings-future.json.corrupt.*"));
    }

    [Fact]
    public void OverlaySessionState_TracksViewModeAndResetsOnDetach()
    {
        var session = new OverlaySessionState();
        Assert.Equal(OverlayViewMode.FullVisual, session.CurrentViewMode);

        session.MarkAttached(1234, StowStrategy.ZBottomAndHideTaskbar);
        session.SetViewMode(OverlayViewMode.CroppedStrip);
        Assert.Equal(OverlayViewMode.CroppedStrip, session.CurrentViewMode);

        session.MarkDetached();
        Assert.Equal(OverlayViewMode.FullVisual, session.CurrentViewMode);
    }
}
