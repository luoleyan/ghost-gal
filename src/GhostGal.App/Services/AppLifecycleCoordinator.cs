using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using GhostGal.App.Hosting;
using GhostGal.Capture;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate;
using GhostGal.Platform.Win32;

namespace GhostGal.App.Services;

public sealed record AttachResult(bool Succeeded, string? Warning, string? ErrorMessage);

public sealed record RoiEditOverlaySnapshot(
    OverlayViewMode PriorMode,
    PixelRect? PriorBounds,
    NormalizedRect? PriorCrop,
    bool ExpandedForEdit);

public sealed record OcrTelemetrySnapshot(
    long StagingReadbackCount,
    long OcrInvocationCount,
    IReadOnlyList<long> RecentOcrLatenciesMs,
    bool OnnxLoadedInMemory);

/// <summary>
/// Coordinates GhostGal runtime lifecycle across M1 + M2 + M3:
/// - Startup unresolved-journal guard & resilient profile/settings loading
/// - Target attach/stow + WGC capture + D3D11 zero-readback projection (Layer 1)
/// - Isolated TextDisguise-only 8Hz ROI diff -> WinRT/ONNX OCR -> Stabilizer -> Async Translation -> StealthTextView (Layer 2)
/// - Peek Visual flash-and-click toggle with 150ms auto-return & Boss Key abort safety
/// - Strict Boss Key ordering & OriginalSnapshot crash recovery.
/// </summary>
public sealed class AppLifecycleCoordinator : IDisposable
{
    private static readonly PixelPoint DefaultOffscreenOrigin = new(-24000, -24000);

    private readonly string _journalPath;
    private readonly ProfileStore _profileStore;
    private readonly AppSettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly IProcessAudioController _audio;
    private readonly ITaskbarTabController _taskbar;
    private readonly GlobalHotkeyService _hotkeys = new();
    private readonly WgcCaptureSession _wgc = new();
    private readonly RoiDiffSampler _roiSampler = new(sampleIntervalMs: 125, changeThreshold: 0.018, debounceMs: 200);
    private readonly WinRtOcrEngine _winRtOcr = new();
    private readonly OnnxModelManager _onnxModelManager;
    private readonly OnnxOcrEngine _onnxOcr;
    private readonly IOcrEngine? _ocrEngineOverride;
    private readonly DialogueStabilizer _stabilizer = new();
    private readonly DialogueHistoryRing _dialogueHistory = new(200);
    private readonly TranslationProviderFactory _translationFactory;
    private readonly TranslationCoordinator _translationCoordinator;
    private readonly PersistentTranslationCacheStore _translationCacheStore;
    private readonly object _cachePersistLock = new();
    private readonly object _cacheIoLock = new();
    private readonly System.Threading.Timer _cacheFlushTimer;
    private readonly bool _hasTranslationOverride;
    private readonly PeekVisualController _peekController = new();
    private readonly TopmostGuard _topmostGuard = new();
    private readonly WarningAggregator _warnings = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dispatcher _dispatcher;
    private readonly object _ocrLock = new();
    private readonly List<long> _recentOcrLatenciesMs = [];

    private DodgeAnimator _dodge = new(normalAlpha: 235, dodgedAlpha: 26, lerpFactor: 0.25);
    private NativeOverlayWindowHost? _host;
    private DispatcherTimer? _runtimeTimer;
    private CandidateWindowInfo? _attachedTarget;
    private GameProfile? _activeProfile;
    private string? _loadedCacheProfileKey;
    private long _cacheGeneration;
    private bool _translationCacheDirty;
    private bool _cacheTimerDisposed;
    private AppSettings _currentSettings;
    private IReadOnlyList<HotkeyRegistrationResult> _lastHotkeyResults = [];
    private PreBossState? _preBossState;
    private bool? _restoreClickThroughAfterBossPeek;
    private CancellationTokenSource? _ocrCts;
    private OverlayViewMode? _pendingModeAfterRoiCrop;
    private int _manualRescanBannerPending;
    private long _ocrInvocationCount;
    private long _lifecycleEpoch;
    private long _lastFgHwnd;
    private long _nextTopmostTickMs;
    private bool _disguiseEventsWired;
    private bool _hotkeysSuspendedForRecording;
    private bool _isMutedUi;
    private bool _disposed;

    public OverlaySessionState SessionState { get; } = new();
    public DiagnosticLogRing Log { get; } = new(200);
    public string JournalPath => _journalPath;
    public ProfileStore ProfileStore => _profileStore;
    public AppSettingsStore SettingsStore => _settingsStore;
    public ISecretStore SecretStore => _secretStore;
    public OnnxModelManager OnnxModelManager => _onnxModelManager;
    public DialogueHistoryRing DialogueHistory => _dialogueHistory;
    public AppSettings CurrentSettings => _currentSettings;
    public GameProfile? ActiveProfile => _activeProfile;
    public CandidateWindowInfo? AttachedTarget => _attachedTarget;
    public NativeOverlayWindowHost? AttachedHost => _host;
    public OverlayViewMode CurrentViewMode => SessionState.CurrentViewMode;
    public bool IsPeekingVisual => _peekController.IsPeeking;
    public bool IsRoiSamplerActive => _roiSampler.IsActive;
    public bool IsOnnxLoaded => _onnxOcr.IsLoaded;
    public IReadOnlyList<HotkeyRegistrationResult> LastHotkeyResults => _lastHotkeyResults;
    public WgcBorderlessStatus? LastBorderlessStatus => _wgc.LastBorderlessStatus;
    public int CallbacksObservedAfterLastPause => _wgc.CallbacksExecutedAfterPause;
    public string? ActiveWarning => _warnings.FormatCombined();

    public bool IsTargetMuted => _isMutedUi;
    public float? CurrentTargetVolume => _activeProfile?.TargetVolume;
    public float? GetTargetLiveVolume()
    {
        if (_attachedTarget is null) return null;
        var st = _audio.TryGetProcessAudioState(_attachedTarget.Pid);
        return st.SessionFound && float.IsFinite(st.Volume) ? Math.Clamp(st.Volume, 0.0f, 1.0f) : null;
    }
    public int CacheEntryCount => _translationCoordinator.CacheEntryCount;
    public long CacheHitCount => _translationCoordinator.CacheHitCount;
    public event Action<string?>? WarningChanged;
    public event Action<OverlayRunState>? RunStateChanged;
    public event Action<bool>? ClickThroughChanged;
    public event Action<bool>? MuteChanged;
    public event Action<float?>? TargetVolumeChanged;
    public event Action? CacheStatsChanged;
    public event Action? RoiCropRequested;
    public event Action? ControlCenterRequested;
    public event Action<string, string>? QuickGlossaryAddRequested;
    public event Action<OverlayViewMode>? ViewModeChanged;
    public event Action<GameProfile?>? ProfileChanged;
    public event Action<AppSettings>? SettingsChanged;
    public event Action<IReadOnlyList<HotkeyRegistrationResult>>? HotkeysChanged;
    public event Action<DialogueHistoryEntry>? DialogueUpdated;

    public AppLifecycleCoordinator(
        string? journalPath = null,
        IProcessAudioController? audio = null,
        ITaskbarTabController? taskbar = null,
        string? profileStorePath = null,
        string? settingsStorePath = null,
        ISecretStore? secretStore = null,
        IOcrEngine? ocrEngineOverride = null,
        ITranslationBackend? translationBackendOverride = null,
        string? onnxModelsDir = null,
        string? translationCacheDir = null)
    {
        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GhostGal");

        _journalPath = string.IsNullOrWhiteSpace(journalPath)
            ? Path.Combine(appDataDir, "active-session.json")
            : journalPath;
        _profileStore = new ProfileStore(string.IsNullOrWhiteSpace(profileStorePath)
            ? Path.Combine(appDataDir, "profiles.json")
            : profileStorePath);
        _settingsStore = new AppSettingsStore(string.IsNullOrWhiteSpace(settingsStorePath)
            ? Path.Combine(appDataDir, "settings.json")
            : settingsStorePath);
        _secretStore = secretStore ?? new DpapiSecretStore(Path.Combine(appDataDir, "secrets.bin"));
        _translationCacheStore = new PersistentTranslationCacheStore(
            string.IsNullOrWhiteSpace(translationCacheDir) ? Path.Combine(appDataDir, "cache") : translationCacheDir,
            maxEntries: 2000);
        _cacheFlushTimer = new System.Threading.Timer(_ => FlushActiveTranslationCache(), null, Timeout.Infinite, Timeout.Infinite);

        _audio = audio ?? new WasapiProcessAudioController();
        _taskbar = taskbar ?? ShellTaskbarTabController.Instance;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _onnxModelManager = new OnnxModelManager(onnxModelsDir);
        _onnxOcr = new OnnxOcrEngine(_onnxModelManager, TimeSpan.FromSeconds(60));
        _ocrEngineOverride = ocrEngineOverride;

        _currentSettings = _settingsStore.Load(out string? settingsWarn);
        if (!string.IsNullOrWhiteSpace(settingsWarn))
        {
            Log.Add("Warn", settingsWarn);
            _warnings.Set("settings", settingsWarn);
        }

        _profileStore.LoadAll(out string? profileWarn);
        if (!string.IsNullOrWhiteSpace(profileWarn))
        {
            Log.Add("Warn", profileWarn);
            _warnings.Set("profile", profileWarn);
        }

        if (_secretStore is DpapiSecretStore dpapiStore)
        {
            string? secretWarn = dpapiStore.ValidateStoreHealth();
            if (!string.IsNullOrWhiteSpace(secretWarn))
            {
                Log.Add("Warn", secretWarn);
                _warnings.Set("secrets", secretWarn);
            }
        }

        _translationFactory = new TranslationProviderFactory(_secretStore);
        _hasTranslationOverride = translationBackendOverride is not null;
        var initialCfg = _currentSettings.EffectiveTranslationConfig;
        var initialBackend = translationBackendOverride ?? _translationFactory.Create(initialCfg);
        _translationCoordinator = new TranslationCoordinator(
            initialBackend,
            cacheCapacity: 2000,
            providerId: _hasTranslationOverride ? null : initialCfg.Provider);
        if (!_hasTranslationOverride)
        {
            _translationCoordinator.UpdateFallbackBackend(
                _translationFactory.CreateFallback(initialCfg),
                initialCfg.FallbackProvider == TranslationProviderId.None ? null : initialCfg.FallbackProvider);
        }
        _translationCoordinator.Completed += OnTranslationCompleted;
        _translationCoordinator.CacheMutated += OnTranslationCacheMutated;

        _wgc.TargetClosed += OnCapturedTargetClosed;
    }

    public bool HasUnresolvedJournal() => RecoveryJournalStore.HasJournalFile(_journalPath);

    public GameProfile? FindProfileForCandidate(CandidateWindowInfo candidate) =>
        _profileStore.FindMatch(candidate.ExePath, candidate.ProcessName);

    public OcrTelemetrySnapshot GetOcrTelemetry()
    {
        lock (_ocrLock)
        {
            return new OcrTelemetrySnapshot(
                StagingReadbackCount: _roiSampler.StagingReadbackCount,
                OcrInvocationCount: Volatile.Read(ref _ocrInvocationCount),
                RecentOcrLatenciesMs: _recentOcrLatenciesMs.ToArray(),
                OnnxLoadedInMemory: _onnxOcr.IsLoaded);
        }
    }

    public void UnloadOnnxModelsNow()
    {
        _onnxOcr.UnloadNow();
        Log.Add("Info", "ONNX PP-OCR sessions manually unloaded.");
    }

    public void UpdateTranslationConfig(TranslationProviderConfig config, string? newApiKey = null, bool clearApiKey = false)
    {
        var normalized = config.Normalize();
        string? secretKey = TranslationSecretKeys.KeyForProvider(normalized.Provider);
        if (secretKey is not null)
        {
            if (clearApiKey)
            {
                _secretStore.SetSecret(secretKey, null);
            }
            else if (!string.IsNullOrEmpty(newApiKey))
            {
                _secretStore.SetSecret(secretKey, newApiKey);
            }
        }

        var prevCfg = _currentSettings.EffectiveTranslationConfig;
        _currentSettings = _currentSettings with { TranslationConfig = normalized };
        try
        {
            _settingsStore.Save(_currentSettings);
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"Failed to save translation config: {ex.Message}");
        }

        if (!_hasTranslationOverride)
        {
            bool routingChanged =
                prevCfg.Provider != normalized.Provider ||
                !string.Equals(prevCfg.EndpointUrl, normalized.EndpointUrl, StringComparison.Ordinal) ||
                prevCfg.FallbackProvider != normalized.FallbackProvider ||
                !string.Equals(prevCfg.FallbackEndpointUrl, normalized.FallbackEndpointUrl, StringComparison.Ordinal);
            if (routingChanged)
            {
                _translationCoordinator.CancelInFlight();
            }
            _translationCoordinator.UpdateBackend(_translationFactory.Create(normalized), normalized.Provider);
            _translationCoordinator.UpdateFallbackBackend(
                _translationFactory.CreateFallback(normalized),
                normalized.FallbackProvider == TranslationProviderId.None ? null : normalized.FallbackProvider);
        }
        if (_secretStore is DpapiSecretStore dpapi && string.IsNullOrWhiteSpace(dpapi.LastWarning))
        {
            ClearWarning("secrets");
        }
        SettingsChanged?.Invoke(_currentSettings);
    }

    public Task<TranslationTestResult> TestTranslationConnectionAsync(
        TranslationProviderConfig draftConfig,
        string? transientApiKey,
        CancellationToken ct) =>
        TranslationConnectionTester.TestAsync(_translationFactory, draftConfig, transientApiKey, ct);

    public bool UpsertGlossaryEntry(string source, string target)
    {
        if (_activeProfile is null) return false;
        string? k = GameProfile.SanitizeSingleLine(source, maxLength: 64);
        string? v = GameProfile.SanitizeSingleLine(target, maxLength: 64);
        if (k is null || v is null) return false;

        bool alreadyExists = _activeProfile.Glossary?.ContainsKey(k) == true;
        int currentCount = _activeProfile.Glossary?.Count ?? 0;
        if (!alreadyExists && currentCount >= GameProfile.MaxGlossaryEntries)
        {
            Log.Add("Warn", $"Glossary cap ({GameProfile.MaxGlossaryEntries}) reached; rejected new entry.");
            _host?.DisguiseView.SetStatusBanner($"术语表已达上限 ({GameProfile.MaxGlossaryEntries} 条)，请先删除旧条目。", isError: true);
            return false;
        }

        UpdateActiveProfile(p =>
        {
            var next = p.Glossary is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(p.Glossary, StringComparer.Ordinal);
            next[k] = v;
            return p with { Glossary = next };
        });
        Log.Add("Info", $"Updated glossary (count={_activeProfile.Glossary?.Count ?? 0}).");
        return true;
    }

    public void RemoveGlossaryEntry(string source)
    {
        if (_activeProfile is null || string.IsNullOrWhiteSpace(source)) return;
        UpdateActiveProfile(p =>
        {
            if (p.Glossary is null || !p.Glossary.ContainsKey(source)) return p;
            var next = new Dictionary<string, string>(p.Glossary, StringComparer.Ordinal);
            next.Remove(source);
            return p with { Glossary = next };
        });
    }

    public bool ForceRetranslateEntry(long sequenceId)
    {
        var snapshot = _dialogueHistory.Snapshot();
        var entry = snapshot.FirstOrDefault(e => e.SequenceId == sequenceId);
        if (entry is null) return false;

        var tConfig = _currentSettings.EffectiveTranslationConfig;
        if (!_hasTranslationOverride && tConfig.Provider == TranslationProviderId.None)
        {
            _host?.DisguiseView.SetStatusBanner("当前未启用翻译后端（请在控制中心配置）", isError: true);
            return false;
        }

        var context = tConfig.UseContext
            ? _dialogueHistory.GetRecentSourceContext(tConfig.ContextWindowSize, excludeSequenceId: entry.SequenceId)
            : [];
        _translationCoordinator.EnqueueManualRetranslate(new TranslationRequest(
            entry.SequenceId,
            entry.OriginalText,
            entry.Speaker,
            context,
            tConfig,
            _activeProfile?.Glossary));
        return true;
    }

    public string ExportProfilesJson(IReadOnlyList<string> profileKeys)
    {
        var all = _profileStore.LoadAll(out _);
        var keySet = new HashSet<string>(profileKeys, StringComparer.OrdinalIgnoreCase);
        var selected = keySet.Count == 0
            ? all
            : all.Where(p => keySet.Contains(p.ProfileKey)).ToArray();
        return ProfileTransferHelper.ExportProfiles(selected);
    }

    public int ImportProfilesJson(string json)
    {
        var imported = ProfileTransferHelper.ImportProfiles(json);
        int count = 0;
        foreach (var p in imported)
        {
            _profileStore.UpsertAndSave(p);
            count++;
            if (_activeProfile is not null &&
                string.Equals(_activeProfile.ProfileKey, p.ProfileKey, StringComparison.OrdinalIgnoreCase))
            {
                UpdateActiveProfile(_ => p);
                SyncActiveProfileRoiAfterExternalReplace(p.DialogueRoi, p.SpeakerRoi);
            }
        }
        Log.Add("Info", $"Imported {count} keyless game profile(s).");
        return count;
    }

    private void SyncActiveProfileRoiAfterExternalReplace(NormalizedRect? dialogueRoi, NormalizedRect? speakerRoi)
    {
        if (!dialogueRoi.HasValue)
        {
            _roiSampler.Disable();
            if (SessionState.CurrentViewMode is OverlayViewMode.CroppedStrip or OverlayViewMode.TextDisguise)
            {
                TrySwitchViewMode(OverlayViewMode.FullVisual);
            }
            else
            {
                _host?.Renderer.SetCropRect(null);
            }
        }
        else if (SessionState.CurrentViewMode == OverlayViewMode.CroppedStrip)
        {
            _host?.Renderer.SetCropRect(dialogueRoi);
        }
        else if (SessionState.CurrentViewMode == OverlayViewMode.TextDisguise && _roiSampler.IsActive)
        {
            _roiSampler.UpdateRoi(dialogueRoi.Value, speakerRoi);
        }
    }

    public bool DeleteProfile(string profileKey)
    {
        bool ok = _profileStore.Delete(profileKey);
        if (ok)
        {
            Log.Add("Info", "Deleted saved game profile.");
        }
        return ok;
    }

    public GameProfile? DuplicateProfile(string sourceProfileKey, string newExeFileName)
    {
        var all = _profileStore.LoadAll(out _);
        var src = all.FirstOrDefault(p => string.Equals(p.ProfileKey, sourceProfileKey, StringComparison.OrdinalIgnoreCase));
        if (src is null || string.IsNullOrWhiteSpace(newExeFileName)) return null;

        string cleanExe = Path.GetFileName(newExeFileName.Trim());
        if (string.IsNullOrWhiteSpace(cleanExe)) return null;
        string newKey = ProfileKeyHelper.ComputeExeHash(cleanExe);
        var copy = (src with { ProfileKey = newKey, ExeFileName = cleanExe }).Normalize();
        _profileStore.UpsertAndSave(copy);
        Log.Add("Info", $"Duplicated profile for {cleanExe}.");
        return copy;
    }

    public string BuildSanitizedDiagnosticBundle()
    {
        var version = typeof(AppLifecycleCoordinator).Assembly.GetName().Version;
        string versionText = version is null ? "0.6.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        string backend = _host?.Renderer.ActiveBackend.ToString() ?? "NotAttached";
        string borderless = LastBorderlessStatus is { } bs
            ? $"Api={bs.ApiAvailable}, Access={bs.AccessStatus}, Set={bs.PropertySetSucceeded}, Notes={bs.Notes}"
            : "NotProbed";
        string strategy = SessionState.CurrentStowStrategy.ToString();
        string[] hotkeys = _lastHotkeyResults
            .Select(r => $"{r.Binding.Action}: {HotkeyFormatter.Format(r.Binding.Modifiers, r.Binding.VirtualKey)} -> {(r.Succeeded ? "OK" : $"FAIL({r.Win32Error})")}")
            .ToArray();

        string?[] secrets =
        [
            _secretStore.GetSecret(TranslationSecretKeys.OpenAiApiKey)?.Trim(),
            _secretStore.GetSecret(TranslationSecretKeys.DeepLApiKey)?.Trim(),
        ];

        string volSummary = _activeProfile?.TargetVolume is { } tv
            ? $"{Math.Round(tv * 100):0}% (Muted={_isMutedUi})"
            : $"Unchanged (Muted={_isMutedUi})";
        string cacheSummary = $"{CacheEntryCount} entries, {CacheHitCount} hits";

        return DiagnosticBundleBuilder.Build(
            appVersion: versionText,
            osDescription: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            dotnetDescription: System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            renderBackend: backend,
            borderlessStatus: borderless,
            stowStrategy: strategy,
            viewMode: SessionState.CurrentViewMode.ToString(),
            activeWarnings: ActiveWarning,
            hotkeysSummary: hotkeys,
            entries: Log.Snapshot(),
            secretsToScrub: secrets,
            targetVolumeSummary: volSummary,
            cacheStatsSummary: cacheSummary);
    }

    public bool SetTargetVolume(float? volume01)
    {
        if (_attachedTarget is null || _activeProfile is null) return false;
        float? normalized = volume01.HasValue && float.IsFinite(volume01.Value)
            ? Math.Clamp(volume01.Value, 0.0f, 1.0f)
            : null;

        bool ok = TargetWindowStower.SetManualAudioVolume(_attachedTarget.Pid, normalized, _journalPath, _audio);
        bool effectivelyRestoredToDefault = false;
        if (!ok && !normalized.HasValue)
        {
            // Only clear saved TargetVolume on reset when no live audio session exists to restore;
            // if a live session exists and WASAPI rejected restore, keep TargetVolume intact so UI/profile stay honest.
            var live = _audio.TryGetProcessAudioState(_attachedTarget.Pid);
            effectivelyRestoredToDefault = !live.SessionFound;
        }

        if (ok || effectivelyRestoredToDefault)
        {
            UpdateActiveProfile(p => p with { TargetVolume = normalized });
            TargetVolumeChanged?.Invoke(normalized);
            Log.Add("Info", normalized.HasValue
                ? $"Target process volume set to {Math.Round(normalized.Value * 100):0}%."
                : "Target process volume restored to original level.");
            return true;
        }

        Log.Add("Warn", normalized.HasValue
            ? $"目标游戏音频会话尚未就绪，未能应用音量 ({Math.Round(normalized.Value * 100):0}%)。"
            : "目标游戏音量恢复失败（音频会话无响应），已保留当前设置以便重试。");
        return false;
    }

    public void SetDimming(float amount)
    {
        float clamped = float.IsFinite(amount) ? Math.Clamp(amount, 0.0f, GameProfile.MaxDimmingAmount) : 0.0f;
        _host?.Renderer.SetDimming(clamped);
        if (_activeProfile is not null)
        {
            UpdateActiveProfile(p => p with { DimmingAmount = clamped });
        }
    }

    public void SetPrivacyBlur(float amount)
    {
        float clamped = float.IsFinite(amount) ? Math.Clamp(amount, 0.0f, 1.0f) : 0.0f;
        _host?.Renderer.SetPrivacyBlur(clamped);
        if (_activeProfile is not null)
        {
            UpdateActiveProfile(p => p with { PrivacyBlurAmount = clamped });
        }
    }

    public DisguiseSkinKind? CycleDisguiseSkin()
    {
        if (_activeProfile is null) return null;
        var next = _activeProfile.ActiveSkin switch
        {
            DisguiseSkinKind.Terminal => DisguiseSkinKind.IdeComment,
            DisguiseSkinKind.IdeComment => DisguiseSkinKind.MinimalReader,
            DisguiseSkinKind.MinimalReader => DisguiseSkinKind.SpreadsheetLog,
            _ => DisguiseSkinKind.Terminal,
        };
        UpdateActiveProfile(p => p with { ActiveSkin = next });
        Log.Add("Info", $"Cycled disguise skin -> {next}.");
        return next;
    }

    public bool ForceOcrRescan()
    {
        if (_attachedTarget is null || _host is null || _activeProfile is null ||
            SessionState.RunState != OverlayRunState.AttachedActive ||
            SessionState.CurrentViewMode != OverlayViewMode.TextDisguise ||
            _peekController.IsPeeking ||
            !_roiSampler.IsActive)
        {
            return false;
        }

        Volatile.Write(ref _manualRescanBannerPending, 1);
        _roiSampler.RequestForceSample();
        if (!_wgc.RequestFreshFrame())
        {
            Volatile.Write(ref _manualRescanBannerPending, 0);
            if (_host.IsShowingDisguise)
            {
                _host.DisguiseView.SetStatusBanner("强制重扫失败：无法触发捕获刷新", isError: true);
            }
            Log.Add("Warn", "Manual ForceOcrRescan aborted because WGC RequestFreshFrame failed.");
            return false;
        }

        if (_host.IsShowingDisguise)
        {
            _host.DisguiseView.SetStatusBanner("正在强制重扫当前对话...");
        }
        Log.Add("Info", "Manual ForceOcrRescan triggered.");
        return true;
    }

    public void UpdateOcrNoiseFilter(bool stripControlSymbols, IReadOnlyList<string> customTerms)
    {
        if (_activeProfile is null) return;
        UpdateActiveProfile(p => p with
        {
            StripOcrControlSymbols = stripControlSymbols,
            OcrNoiseTerms = customTerms?.ToList() ?? new List<string>(),
        });
    }

    public void ClearActiveGameTranslationCache()
    {
        if (_disposed) return;
        string? keyToDelete;
        lock (_cacheIoLock)
        {
            lock (_cachePersistLock)
            {
                _cacheGeneration++;
                if (!_cacheTimerDisposed)
                {
                    _cacheFlushTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                _translationCacheDirty = false;
                _translationCoordinator.LoadCacheSnapshot([]);
                keyToDelete = _loadedCacheProfileKey;
            }
            if (!string.IsNullOrWhiteSpace(keyToDelete))
            {
                _translationCacheStore.Delete(keyToDelete);
            }
        }
        CacheStatsChanged?.Invoke();
        Log.Add("Info", "Cleared persistent translation cache for active game.");
    }

    public CandidateWindowInfo? FindReconnectableLastCandidate(IReadOnlyList<CandidateWindowInfo> candidates)
    {
        if (HasUnresolvedJournal() || SessionState.RunState != OverlayRunState.Detached)
        {
            return null;
        }

        string? lastKey = _currentSettings.LastAttachedProfileKey;
        string? lastExe = _currentSettings.SanitizedLastAttachedExeName;
        if (string.IsNullOrWhiteSpace(lastKey) && string.IsNullOrWhiteSpace(lastExe))
        {
            return null;
        }

        foreach (var c in candidates)
        {
            if (c.IsElevatedOrInaccessible) continue;
            string candKey = ProfileKeyHelper.ComputeExeHash(
                string.IsNullOrWhiteSpace(c.ExePath) ? c.ProcessName : c.ExePath);
            if (!string.IsNullOrWhiteSpace(lastKey) && string.Equals(candKey, lastKey, StringComparison.OrdinalIgnoreCase))
            {
                return c;
            }
        }

        if (!string.IsNullOrWhiteSpace(lastExe))
        {
            foreach (var c in candidates)
            {
                if (c.IsElevatedOrInaccessible) continue;
                if (string.Equals(c.ProcessName, lastExe, StringComparison.OrdinalIgnoreCase))
                {
                    return c;
                }
            }
        }

        return null;
    }

    public AttachResult QuickReconnectLastGame(NativeOverlayWindowHost host)
    {
        if (HasUnresolvedJournal())
        {
            return new AttachResult(false, null, "检测到上次未完成恢复的 active-session.json，请先执行安全恢复。");
        }

        var candidates = TargetWindowInspector.EnumerateCandidateWindows(host.TopHwnd);
        var match = FindReconnectableLastCandidate(candidates);
        if (match is null)
        {
            return new AttachResult(false, null, "上次游玩的游戏当前未运行或处于高权限 UIPI 隔离状态。");
        }

        var saved = FindProfileForCandidate(match);
        var strategy = saved?.StowStrategy ?? RecoveryDefaults.DefaultStowStrategy;
        return Attach(match, strategy, host);
    }

    private void OnTranslationCacheMutated()
    {
        if (_disposed) return;
        lock (_cachePersistLock)
        {
            if (_cacheTimerDisposed || string.IsNullOrWhiteSpace(_loadedCacheProfileKey)) return;
            _cacheGeneration++;
            _translationCacheDirty = true;
            _cacheFlushTimer.Change(2000, Timeout.Infinite);
        }
        try { _dispatcher.BeginInvoke(() => CacheStatsChanged?.Invoke()); } catch { }
    }

    private void FlushActiveTranslationCache()
    {
        lock (_cacheIoLock)
        {
            string? key;
            long capturedGen;
            IReadOnlyList<KeyValuePair<string, string>>? snapshot;
            lock (_cachePersistLock)
            {
                if (!_cacheTimerDisposed)
                {
                    _cacheFlushTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                if (!_translationCacheDirty || string.IsNullOrWhiteSpace(_loadedCacheProfileKey))
                {
                    return;
                }
                key = _loadedCacheProfileKey;
                capturedGen = _cacheGeneration;
                snapshot = _translationCoordinator.ExportCacheSnapshot();
            }

            try
            {
                _translationCacheStore.Save(key, snapshot);
                lock (_cachePersistLock)
                {
                    if (_cacheGeneration == capturedGen)
                    {
                        _translationCacheDirty = false;
                    }
                    else if (_translationCacheDirty && !_cacheTimerDisposed && !string.IsNullOrWhiteSpace(_loadedCacheProfileKey))
                    {
                        _cacheFlushTimer.Change(2000, Timeout.Infinite);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Add("Warn", $"Failed to save persistent translation cache: {PathSanitizer.SanitizeText(ex.Message)}");
            }
        }
    }

    public void ClearTranslationSecret(TranslationProviderId provider)
    {
        string? secretKey = TranslationSecretKeys.KeyForProvider(provider);
        if (secretKey is null) return;
        _secretStore.SetSecret(secretKey, null);
        if (!_hasTranslationOverride)
        {
            var cfg = _currentSettings.EffectiveTranslationConfig;
            if (cfg.Provider == provider)
            {
                _translationCoordinator.CancelInFlight();
                _translationCoordinator.UpdateBackend(_translationFactory.Create(cfg), cfg.Provider);
            }
            if (cfg.FallbackProvider == provider)
            {
                _translationCoordinator.CancelInFlight();
                _translationCoordinator.UpdateFallbackBackend(_translationFactory.CreateFallback(cfg), cfg.FallbackProvider);
            }
        }
        if (_secretStore is DpapiSecretStore dpapi && string.IsNullOrWhiteSpace(dpapi.LastWarning))
        {
            ClearWarning("secrets");
        }
        Log.Add("Info", $"Cleared DPAPI secret for translation provider {provider}.");
    }

    public RestoreReport RecoverFromJournal()
    {
        var report = TargetWindowStower.RestoreFromJournal(_journalPath, _audio, taskbarController: _taskbar);
        Log.Add(report.JournalDeleted ? "Info" : "Warn", $"Journal recovery: {report.IdentityStatus} | {report.Summary}");
        return report;
    }

    public void SetWarning(string key, string? message)
    {
        _warnings.Set(key, message);
        PublishWarnings();
    }

    public void ClearWarning(string key)
    {
        _warnings.Clear(key);
        PublishWarnings();
    }

    private void PublishWarnings()
    {
        string? combined = _warnings.FormatCombined();
        _host?.Chrome.UpdateWarning(combined);
        WarningChanged?.Invoke(combined);
    }

    public IReadOnlyList<HotkeyBinding> GetActiveHotkeyBindings()
    {
        if (_currentSettings.ActiveHotkeyPreset == HotkeyPresetKind.Custom && _currentSettings.CustomHotkeys.Count > 0)
        {
            return HotkeyPresets.EnsureAllActionsPresent(_currentSettings.CustomHotkeys);
        }
        return HotkeyPresets.GetPreset(_currentSettings.ActiveHotkeyPreset);
    }

    public void PersistThemeMode(AppThemeMode mode)
    {
        if (_currentSettings.ThemeMode == mode) return;
        _currentSettings = _currentSettings with { ThemeMode = mode };
        try
        {
            _settingsStore.Save(_currentSettings);
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"Failed to save theme mode: {ex.Message}");
        }
        SettingsChanged?.Invoke(_currentSettings);
    }

    public void SuspendHotkeysForRecording()
    {
        _hotkeysSuspendedForRecording = true;
        _hotkeys.UnregisterAll();
    }

    public void ResumeHotkeysAfterRecording()
    {
        _hotkeysSuspendedForRecording = false;
        if (_host is not null && SessionState.RunState != OverlayRunState.Detached)
        {
            RegisterActiveHotkeys(_host.TopHwnd);
        }
    }

    public IReadOnlyList<HotkeyRegistrationResult> ApplyHotkeySettings(
        HotkeyPresetKind preset,
        IReadOnlyList<HotkeyBinding> bindings)
    {
        _hotkeysSuspendedForRecording = false;
        var customList = preset == HotkeyPresetKind.Custom
            ? bindings.ToList()
            : new List<HotkeyBinding>();

        _currentSettings = _currentSettings with
        {
            ActiveHotkeyPreset = preset,
            CustomHotkeys = customList,
        };

        try
        {
            _settingsStore.Save(_currentSettings);
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"Failed to save hotkey settings: {ex.Message}");
        }

        SettingsChanged?.Invoke(_currentSettings);

        if (_host is not null && SessionState.RunState != OverlayRunState.Detached)
        {
            return RegisterActiveHotkeys(_host.TopHwnd);
        }

        _lastHotkeyResults = [];
        HotkeysChanged?.Invoke(_lastHotkeyResults);
        return _lastHotkeyResults;
    }

    private IReadOnlyList<HotkeyRegistrationResult> RegisterActiveHotkeys(nint hostHwnd)
    {
        if (_hotkeysSuspendedForRecording)
        {
            return _lastHotkeyResults;
        }

        var bindings = GetActiveHotkeyBindings();
        _lastHotkeyResults = _hotkeys.RegisterAll(hostHwnd, bindings);
        var hkFailed = _lastHotkeyResults.Where(r => !r.Succeeded).Select(r => r.Binding.Action.ToString()).ToList();
        if (hkFailed.Count > 0)
        {
            _warnings.Set("hotkey", $"热键冲突: {string.Join(",", hkFailed)}");
        }
        else
        {
            _warnings.Clear("hotkey");
        }

        PublishWarnings();
        _host?.DisguiseView.UpdateHotkeyTooltips(bindings);
        HotkeysChanged?.Invoke(_lastHotkeyResults);
        return _lastHotkeyResults;
    }

    public AttachResult Attach(CandidateWindowInfo target, StowStrategy strategy, NativeOverlayWindowHost host)
    {
        if (target.IsElevatedOrInaccessible)
        {
            string msg = $"目标进程 ({target.ProcessName}) 处于更高权限 (UIPI)，无法附着或转发输入。请取消游戏管理员运行或同步提权。";
            Log.Add("Warn", msg);
            return new AttachResult(false, msg, msg);
        }

        if (HasUnresolvedJournal())
        {
            string msg = "检测到上次未完成恢复的 active-session.json，已阻止新附着；请先执行安全恢复。";
            Log.Add("Warn", msg);
            return new AttachResult(false, msg, msg);
        }

        try
        {
            DetachAndRestore();
            Interlocked.Increment(ref _lifecycleEpoch);
            ClearSessionWarnings();
            _host = host;
            WireHostEvents(host);

            string profileKey = ProfileKeyHelper.ComputeExeHash(
                string.IsNullOrWhiteSpace(target.ExePath) ? target.ProcessName : target.ExePath);
            var existing = _profileStore.FindMatch(target.ExePath, target.ProcessName);
            GameProfile profile;
            if (existing is not null)
            {
                profile = (existing with
                {
                    ExeFileName = target.ProcessName,
                    StowStrategy = strategy,
                }).Normalize();
            }
            else
            {
                var detected = EngineHeuristicDetector.Detect(target.ClassName, target.ProcessName);
                profile = (GameProfile.CreateDefault(profileKey, target.ProcessName, detected.Preset) with
                {
                    StowStrategy = strategy,
                    BossKeyHideTargetWindow = strategy != StowStrategy.KeepInPlace,
                }).Normalize();
                if (detected.IsConfident)
                {
                    Log.Add("Info", $"Engine heuristic matched {detected.EngineDisplayName} ({detected.Preset}) for {profile.ExeFileName}.");
                }
            }

            var stow = TargetWindowStower.Stow(
                target.Hwnd, strategy, DefaultOffscreenOrigin, _journalPath, _audio, taskbarController: _taskbar);

            _roiSampler.Disable();
            _stabilizer.Reset();
            _dialogueHistory.Clear();
            _peekController.AbortOnLifecycleInterrupt();
            _pendingModeAfterRoiCrop = null;

            var borderless = _wgc.Start(target.Hwnd, host.Renderer.Device, (tex, nowMs, _) =>
            {
                if (SessionState.CurrentViewMode == OverlayViewMode.TextDisguise && !_peekController.IsPeeking)
                {
                    if (_roiSampler.ShouldSampleAt(nowMs))
                    {
                        host.Renderer.ExecuteUnderDeviceLock(ctx => _roiSampler.TrySampleFrame(ctx, tex, nowMs));
                    }
                }
                else
                {
                    host.Renderer.RenderTexture(tex);
                }
            });

            if (!string.IsNullOrWhiteSpace(stow.Warning)) _warnings.Set("stow", stow.Warning);
            if (!borderless.PropertySetSucceeded) _warnings.Set("borderless", $"去黄框已降级: {borderless.AccessStatus}");

            _attachedTarget = target;
            _activeProfile = profile;
            _preBossState = null;
            _isMutedUi = _audio.TryGetProcessAudioState(target.Pid).IsMuted;
            SessionState.MarkAttached(target.Hwnd, strategy);
            SessionState.SetViewMode(OverlayViewMode.FullVisual);

            // Load per-game persistent translation cache into memory.
            var persistedEntries = _translationCacheStore.Load(profile.ProfileKey, out string? cacheWarn);
            lock (_cacheIoLock)
            {
                lock (_cachePersistLock)
                {
                    _cacheGeneration++;
                    _loadedCacheProfileKey = profile.ProfileKey;
                    _translationCacheDirty = false;
                    _translationCoordinator.LoadCacheSnapshot(persistedEntries);
                }
            }
            if (!string.IsNullOrWhiteSpace(cacheWarn))
            {
                Log.Add("Warn", cacheWarn);
            }
            CacheStatsChanged?.Invoke();

            // Apply saved per-game custom volume via write-ahead journal if configured.
            if (profile.TargetVolume.HasValue)
            {
                bool volApplied = TargetWindowStower.SetManualAudioVolume(target.Pid, profile.TargetVolume.Value, _journalPath, _audio);
                if (!volApplied)
                {
                    Log.Add("Warn", $"目标游戏音频会话尚未就绪，暂未应用已保存的预设音量 ({Math.Round(profile.TargetVolume.Value * 100):0}%)。");
                }
            }
            TargetVolumeChanged?.Invoke(profile.TargetVolume);

            // Remember last attached game (sanitized filename + profile key only, zero local path).
            _currentSettings = _currentSettings with
            {
                LastAttachedProfileKey = profile.ProfileKey,
                LastAttachedExeName = profile.ExeFileName,
            };
            try { _settingsStore.Save(_currentSettings); } catch { }

            _topmostGuard.ResetBackoff();
            _dodge = new DodgeAnimator(profile.NormalAlpha, profile.DodgedAlpha, lerpFactor: 0.25);
            _dodge.Reset(profile.NormalAlpha);

            host.SetDisplaySurfaceMode(showDisguise: false);
            host.Renderer.SetCropRect(null);
            host.Renderer.SetDesaturation(profile.DesaturationAmount);
            host.Renderer.SetDimming(profile.DimmingAmount);
            host.Renderer.SetPrivacyBlur(profile.PrivacyBlurAmount);
            if (profile.ModeBounds.TryGetValue(OverlayViewMode.FullVisual, out var savedFullBounds))
            {
                host.SetBounds(ClampBoundsToActiveMonitors(savedFullBounds));
            }

            host.SetAlpha(profile.NormalAlpha);
            host.SetClickThrough(false);
            ApplyExcludeFromCaptureLocked(profile.ExcludeFromCapture);
            UpdateKeepInPlaceWarningLocked();

            RegisterActiveHotkeys(host.TopHwnd);

            host.SetVisible(true);
            host.Chrome.UpdateTargetLabel($"{target.ProcessName} [{strategy}]");
            host.Chrome.UpdateMuteVisual(_isMutedUi);
            host.Chrome.UpdateViewModeVisual(OverlayViewMode.FullVisual);
            host.Chrome.UpdatePeekVisual(false);

            TryPersistActiveProfile();
            PublishWarnings();
            string? combinedWarn = _warnings.FormatCombined();
            RunStateChanged?.Invoke(SessionState.RunState);
            ViewModeChanged?.Invoke(OverlayViewMode.FullVisual);
            ProfileChanged?.Invoke(_activeProfile);

            StartRuntimeTimer();
            Log.Add("Info", $"Attached {target.ProcessName} via {strategy} (backend={host.Renderer.ActiveBackend}).");
            return new AttachResult(true, combinedWarn, null);
        }
        catch (Exception ex)
        {
            try { _roiSampler.Disable(); } catch { }
            try { _wgc.Pause(); } catch { }
            try { TargetWindowStower.RestoreFromJournal(_journalPath, _audio, taskbarController: _taskbar); } catch { }
            string err = $"附着失败并已尝试安全回滚: {ex.Message}";
            Log.Add("Error", err);
            return new AttachResult(false, err, err);
        }
    }

    public bool TrySwitchViewMode(OverlayViewMode mode)
    {
        if (_attachedTarget is null || _host is null || _activeProfile is null || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return false;
        }

        if ((mode == OverlayViewMode.CroppedStrip || mode == OverlayViewMode.TextDisguise) && !_activeProfile.DialogueRoi.HasValue)
        {
            _pendingModeAfterRoiCrop = mode;
            Log.Add("Info", $"{mode} requested without DialogueRoi; opening ROI crop editor.");
            RoiCropRequested?.Invoke();
            return false;
        }

        _pendingModeAfterRoiCrop = null;
        Volatile.Write(ref _manualRescanBannerPending, 0);
        var peekExit = _peekController.ExitPeek();
        if (peekExit.WasPeeking)
        {
            _host.Chrome.UpdatePeekVisual(false);
        }

        var outgoing = SessionState.CurrentViewMode;
        var currentBounds = _host.GetWindowBounds();
        // Never overwrite ModeBounds[TextDisguise] with expanded FullVisual Peek bounds!
        if (currentBounds.HasValue && !peekExit.WasPeeking)
        {
            var updatedBounds = new Dictionary<OverlayViewMode, PixelRect>(_activeProfile.ModeBounds)
            {
                [outgoing] = currentBounds.Value,
            };
            _activeProfile = _activeProfile with { ModeBounds = updatedBounds };
        }

        if (outgoing == OverlayViewMode.TextDisguise && mode != OverlayViewMode.TextDisguise)
        {
            Interlocked.Increment(ref _lifecycleEpoch);
        }

        SessionState.SetViewMode(mode);

        if (mode == OverlayViewMode.TextDisguise)
        {
            _onnxOcr.CancelIdleUnload();
            _host.Renderer.SetCropRect(null);
            _host.SetDisplaySurfaceMode(showDisguise: true);
            EnsureDisguiseEventsWired(_host);
            _host.DisguiseView.ApplyDisguiseAppearance(
                _activeProfile.ActiveSkin,
                _activeProfile.DisguiseFontSize,
                _activeProfile.DisguiseLineHeight,
                _activeProfile.CustomDisguiseHeaderTitle,
                _activeProfile.CustomDisguiseStatusText,
                _activeProfile.StealthAutoHideButtons);
            _host.DisguiseView.SetTranslationMode(_activeProfile.TranslationMode);
            _host.DisguiseView.UpdateHotkeyTooltips(GetActiveHotkeyBindings());
            _host.DisguiseView.UpdateDialogue(_dialogueHistory.Snapshot());

            if (_activeProfile.ModeBounds.TryGetValue(OverlayViewMode.TextDisguise, out var savedDisguise))
            {
                _host.SetBounds(ClampBoundsToActiveMonitors(savedDisguise));
            }

            _roiSampler.Enable(
                _host.Renderer.Device,
                _activeProfile.DialogueRoi!.Value,
                _activeProfile.SpeakerRoi,
                OnStableRoiCaptured);
            // Prompt an immediate fresh WGC frame so completely static ADV dialogue scenes read right away.
            _roiSampler.RequestForceSample();
            _wgc.RequestFreshFrame();
        }
        else
        {
            // Leaving TextDisguise: immediately disable staging readbacks and schedule 60s ONNX idle unload!
            _roiSampler.Disable();
            CancelInFlightOcr();
            _translationCoordinator.CancelInFlight();
            if (outgoing == OverlayViewMode.TextDisguise)
            {
                _onnxOcr.ScheduleIdleUnload();
            }

            _host.SetDisplaySurfaceMode(showDisguise: false);
            NormalizedRect? targetCrop = mode == OverlayViewMode.CroppedStrip ? _activeProfile.DialogueRoi : null;
            _host.Renderer.SetCropRect(targetCrop);

            if (_activeProfile.ModeBounds.TryGetValue(mode, out var savedIncoming))
            {
                _host.SetBounds(ClampBoundsToActiveMonitors(savedIncoming));
            }
            else if (mode == OverlayViewMode.CroppedStrip && currentBounds.HasValue)
            {
                var workArea = MonitorEnumerator.TryGetMonitorForWindow(_host.TopHwnd)?.WorkArea
                    ?? TargetWindowInspector.TryGetMonitorWorkArea(_host.TopHwnd)
                    ?? currentBounds.Value;
                var stripRect = LayoutMath.ComputeInitialCroppedStripRect(currentBounds.Value, _host.ChromeHeightPx, workArea);
                _host.SetBounds(stripRect);
            }
        }

        _host.Chrome.UpdateViewModeVisual(mode);
        _host.Chrome.UpdatePeekVisual(false);
        TryPersistActiveProfile();
        ViewModeChanged?.Invoke(mode);
        ProfileChanged?.Invoke(_activeProfile);
        Log.Add("Info", $"Switched view mode: {outgoing} -> {mode}.");
        return true;
    }

    public bool ToggleCropStripViewMode() =>
        SessionState.CurrentViewMode == OverlayViewMode.CroppedStrip
            ? TrySwitchViewMode(OverlayViewMode.FullVisual)
            : TrySwitchViewMode(OverlayViewMode.CroppedStrip);

    public bool ToggleTextDisguiseViewMode() =>
        SessionState.CurrentViewMode == OverlayViewMode.TextDisguise
            ? TrySwitchViewMode(OverlayViewMode.FullVisual)
            : TrySwitchViewMode(OverlayViewMode.TextDisguise);

    public bool TogglePeekVisual()
    {
        if (_attachedTarget is null || _host is null || _activeProfile is null || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return false;
        }

        if (_peekController.IsPeeking)
        {
            ExitPeekToTextDisguise();
            return true;
        }

        if (SessionState.CurrentViewMode != OverlayViewMode.TextDisguise)
        {
            return false;
        }

        // Save TextDisguise bounds before expanding to FullVisual for interactive choice/menu clicking.
        var curDisguiseBounds = _host.GetWindowBounds();
        if (curDisguiseBounds.HasValue)
        {
            SaveCurrentModeBounds(curDisguiseBounds.Value);
        }

        if (!_peekController.TryEnterPeek(SessionState.ClickThroughEnabled, _activeProfile.PeekAutoReturnOnClick))
        {
            return false;
        }

        Interlocked.Increment(ref _lifecycleEpoch);
        CancelInFlightOcr();
        _roiSampler.Disable();
        _host.SetDisplaySurfaceMode(showDisguise: false);
        _host.Renderer.SetCropRect(null);

        if (_activeProfile.ModeBounds.TryGetValue(OverlayViewMode.FullVisual, out var savedFull))
        {
            _host.SetBounds(ClampBoundsToActiveMonitors(savedFull));
        }
        else if (curDisguiseBounds.HasValue)
        {
            var cur = curDisguiseBounds.Value;
            var fallback = new PixelRect(cur.Left, cur.Top, cur.Left + Math.Max(640, cur.Width), cur.Top + Math.Max(420, cur.Height));
            _host.SetBounds(ClampBoundsToActiveMonitors(fallback));
        }

        SetClickThrough(false);
        _host.Chrome.UpdatePeekVisual(true);
        Log.Add("Info", $"Entered PeekVisual (autoReturn={_activeProfile.PeekAutoReturnOnClick}).");
        return true;
    }

    private void ExitPeekToTextDisguise()
    {
        if (_host is null || _activeProfile is null) return;
        var exit = _peekController.ExitPeek();
        if (!exit.WasPeeking) return;

        if (SessionState.RunState != OverlayRunState.AttachedActive || SessionState.CurrentViewMode != OverlayViewMode.TextDisguise)
        {
            return;
        }

        _host.SetDisplaySurfaceMode(showDisguise: true);
        _host.DisguiseView.ApplyDisguiseAppearance(
            _activeProfile.ActiveSkin,
            _activeProfile.DisguiseFontSize,
            _activeProfile.DisguiseLineHeight,
            _activeProfile.CustomDisguiseHeaderTitle,
            _activeProfile.CustomDisguiseStatusText,
            _activeProfile.StealthAutoHideButtons);
        _host.DisguiseView.SetTranslationMode(_activeProfile.TranslationMode);
        if (_activeProfile.ModeBounds.TryGetValue(OverlayViewMode.TextDisguise, out var savedDisguise))
        {
            _host.SetBounds(ClampBoundsToActiveMonitors(savedDisguise));
        }

        SetClickThrough(exit.RestoreClickThrough);
        _host.Chrome.UpdatePeekVisual(false);

        if (_activeProfile.DialogueRoi.HasValue)
        {
            _roiSampler.Enable(_host.Renderer.Device, _activeProfile.DialogueRoi.Value, _activeProfile.SpeakerRoi, OnStableRoiCaptured);
            _roiSampler.NotifyAdvanceTriggered();
            _wgc.RequestFreshFrame();
        }
        Log.Add("Info", $"Exited PeekVisual back to TextDisguise (restoredClickThrough={exit.RestoreClickThrough}).");
    }

    public void ApplyDialogueRoi(NormalizedRect? roi, bool switchToCroppedStrip = true)
    {
        if (_activeProfile is null) return;
        ApplyDualRoi(roi, _activeProfile.SpeakerRoi, switchToCroppedStrip);
    }

    public void ApplySpeakerRoi(NormalizedRect? roi)
    {
        if (_activeProfile is null) return;
        ApplyDualRoi(_activeProfile.DialogueRoi, roi, switchToCroppedStrip: false);
    }

    public void ApplyDualRoi(NormalizedRect? dialogueRoi, NormalizedRect? speakerRoi, bool switchToCroppedStrip = true)
    {
        if (_activeProfile is null) return;
        _activeProfile = (_activeProfile with
        {
            DialogueRoi = dialogueRoi,
            SpeakerRoi = speakerRoi,
        }).Normalize();
        TryPersistActiveProfile();

        if (!dialogueRoi.HasValue)
        {
            _pendingModeAfterRoiCrop = null;
            if (SessionState.CurrentViewMode is OverlayViewMode.CroppedStrip or OverlayViewMode.TextDisguise)
            {
                TrySwitchViewMode(OverlayViewMode.FullVisual);
            }
            else
            {
                _host?.Renderer.SetCropRect(null);
            }
        }
        else if (_pendingModeAfterRoiCrop is { } pendingMode)
        {
            _pendingModeAfterRoiCrop = null;
            TrySwitchViewMode(pendingMode);
        }
        else if (switchToCroppedStrip && SessionState.CurrentViewMode == OverlayViewMode.FullVisual)
        {
            TrySwitchViewMode(OverlayViewMode.CroppedStrip);
        }
        else if (SessionState.CurrentViewMode == OverlayViewMode.CroppedStrip)
        {
            _host?.Renderer.SetCropRect(dialogueRoi);
        }
        else if (SessionState.CurrentViewMode == OverlayViewMode.TextDisguise && _roiSampler.IsActive)
        {
            _roiSampler.UpdateRoi(dialogueRoi.Value, speakerRoi);
        }

        ProfileChanged?.Invoke(_activeProfile);
    }

    public RoiEditOverlaySnapshot? BeginRoiEditOverlayExpansion()
    {
        if (_host is null || _activeProfile is null || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return null;
        }

        // If PeekVisual is active, exit it cleanly first so TextDisguise bounds are captured
        // and EndRoiEditOverlay never leaves _peekController.IsPeeking stuck true.
        if (_peekController.IsPeeking)
        {
            ExitPeekToTextDisguise();
        }

        var priorMode = SessionState.CurrentViewMode;
        var priorBounds = _host.GetWindowBounds();
        var priorCrop = priorMode == OverlayViewMode.CroppedStrip ? _activeProfile.DialogueRoi : null;

        if (priorMode == OverlayViewMode.TextDisguise)
        {
            _roiSampler.Disable();
            _host.SetDisplaySurfaceMode(showDisguise: false);
        }
        _host.Renderer.SetCropRect(null);

        bool expanded = false;
        if (priorBounds.HasValue && (priorMode != OverlayViewMode.FullVisual || priorBounds.Value.Height < 320))
        {
            PixelRect targetExpanded;
            if (_activeProfile.ModeBounds.TryGetValue(OverlayViewMode.FullVisual, out var savedFull) &&
                savedFull.Width >= 480 && savedFull.Height >= 320)
            {
                targetExpanded = ClampBoundsToActiveMonitors(savedFull);
            }
            else
            {
                var cur = priorBounds.Value;
                int w = Math.Max(640, cur.Width);
                int h = Math.Max(420, (int)Math.Round(w * 9.0 / 16.0) + _host.ChromeHeightPx);
                var proposed = new PixelRect(cur.Left, cur.Bottom - h, cur.Left + w, cur.Bottom);
                targetExpanded = ClampBoundsToActiveMonitors(proposed);
            }

            _host.SetBounds(targetExpanded);
            expanded = true;
        }

        return new RoiEditOverlaySnapshot(priorMode, priorBounds, priorCrop, expanded);
    }

    public void EndRoiEditOverlay(RoiEditOverlaySnapshot snapshot, bool restorePriorBoundsAndCrop)
    {
        if (_host is null || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return;
        }

        if (restorePriorBoundsAndCrop)
        {
            _pendingModeAfterRoiCrop = null;
            if (snapshot.ExpandedForEdit && snapshot.PriorBounds.HasValue)
            {
                _host.SetBounds(ClampBoundsToActiveMonitors(snapshot.PriorBounds.Value));
            }
            if (snapshot.PriorMode == OverlayViewMode.TextDisguise && _activeProfile?.DialogueRoi is { } roi)
            {
                _host.SetDisplaySurfaceMode(showDisguise: true);
                _roiSampler.Enable(_host.Renderer.Device, roi, _activeProfile.SpeakerRoi, OnStableRoiCaptured);
                _roiSampler.RequestForceSample();
                _wgc.RequestFreshFrame();
            }
            else
            {
                _host.Renderer.SetCropRect(snapshot.PriorCrop);
            }
        }
        else if (snapshot.ExpandedForEdit && snapshot.PriorMode == OverlayViewMode.CroppedStrip && snapshot.PriorBounds.HasValue)
        {
            _host.SetBounds(ClampBoundsToActiveMonitors(snapshot.PriorBounds.Value));
        }
        else if (snapshot.PriorMode == OverlayViewMode.TextDisguise)
        {
            if (snapshot.ExpandedForEdit && snapshot.PriorBounds.HasValue)
            {
                _host.SetBounds(ClampBoundsToActiveMonitors(snapshot.PriorBounds.Value));
            }
            _host.SetDisplaySurfaceMode(showDisguise: true);
            if (_activeProfile?.DialogueRoi is { } roi)
            {
                _roiSampler.Enable(_host.Renderer.Device, roi, _activeProfile.SpeakerRoi, OnStableRoiCaptured);
                _roiSampler.RequestForceSample();
                _wgc.RequestFreshFrame();
            }
        }
    }

    public void PreviewVisualSettings(
        byte? normalAlpha = null,
        byte? dodgedAlpha = null,
        float? desaturation = null,
        float? dimming = null,
        float? privacyBlur = null)
    {
        if (normalAlpha.HasValue)
        {
            byte clamped = Math.Clamp(normalAlpha.Value, (byte)38, (byte)255);
            _dodge.NormalAlpha = clamped;
            if (!SessionState.ClickThroughEnabled)
            {
                _dodge.Reset(clamped);
                _host?.SetAlpha(clamped);
            }
        }

        if (dodgedAlpha.HasValue)
        {
            _dodge.DodgedAlpha = Math.Clamp(dodgedAlpha.Value, (byte)13, (byte)255);
        }

        if (desaturation.HasValue)
        {
            float clamped = float.IsFinite(desaturation.Value) ? Math.Clamp(desaturation.Value, 0.0f, 1.0f) : 0.0f;
            _host?.Renderer.SetDesaturation(clamped);
        }

        if (dimming.HasValue)
        {
            float clamped = float.IsFinite(dimming.Value) ? Math.Clamp(dimming.Value, 0.0f, GameProfile.MaxDimmingAmount) : 0.0f;
            _host?.Renderer.SetDimming(clamped);
        }

        if (privacyBlur.HasValue)
        {
            float clamped = float.IsFinite(privacyBlur.Value) ? Math.Clamp(privacyBlur.Value, 0.0f, 1.0f) : 0.0f;
            _host?.Renderer.SetPrivacyBlur(clamped);
        }
    }

    public void PreviewDisguiseTypography(double? fontSize = null, double? lineHeight = null)
    {
        if (_host is null || _activeProfile is null) return;
        double effectiveFont = fontSize.HasValue && double.IsFinite(fontSize.Value)
            ? Math.Clamp(fontSize.Value, 10.0, 22.0)
            : _activeProfile.DisguiseFontSize;
        double effectiveLine = lineHeight.HasValue && double.IsFinite(lineHeight.Value)
            ? Math.Clamp(lineHeight.Value, 1.0, 2.0)
            : _activeProfile.DisguiseLineHeight;

        _host.DisguiseView.ApplyDisguiseAppearance(
            _activeProfile.ActiveSkin,
            effectiveFont,
            effectiveLine,
            _activeProfile.CustomDisguiseHeaderTitle,
            _activeProfile.CustomDisguiseStatusText,
            _activeProfile.StealthAutoHideButtons);
    }

    public void UpdateActiveProfile(Func<GameProfile, GameProfile> mutate)
    {
        if (_activeProfile is null) return;
        var next = mutate(_activeProfile).Normalize();
        _activeProfile = next;

        _dodge.NormalAlpha = next.NormalAlpha;
        _dodge.DodgedAlpha = next.DodgedAlpha;
        if (!SessionState.ClickThroughEnabled)
        {
            _dodge.Reset(next.NormalAlpha);
            _host?.SetAlpha(next.NormalAlpha);
        }

        _host?.Renderer.SetDesaturation(next.DesaturationAmount);
        _host?.Renderer.SetDimming(next.DimmingAmount);
        _host?.Renderer.SetPrivacyBlur(next.PrivacyBlurAmount);
        if (_host is not null && _host.IsShowingDisguise)
        {
            _host.DisguiseView.ApplyDisguiseAppearance(
                next.ActiveSkin,
                next.DisguiseFontSize,
                next.DisguiseLineHeight,
                next.CustomDisguiseHeaderTitle,
                next.CustomDisguiseStatusText,
                next.StealthAutoHideButtons);
            _host.DisguiseView.SetTranslationMode(next.TranslationMode);
        }

        ApplyExcludeFromCaptureLocked(next.ExcludeFromCapture);
        UpdateKeepInPlaceWarningLocked();
        PublishWarnings();

        TryPersistActiveProfile();
        ProfileChanged?.Invoke(_activeProfile);
    }

    private void OnStableRoiCaptured(RoiFrameBitmap dialogueBmp, RoiFrameBitmap? speakerBmp)
    {
        if (_disposed ||
            SessionState.CurrentViewMode != OverlayViewMode.TextDisguise ||
            SessionState.RunState != OverlayRunState.AttachedActive ||
            _peekController.IsPeeking)
        {
            return;
        }

        var profile = _activeProfile;
        if (profile is null) return;

        long myEpoch = Volatile.Read(ref _lifecycleEpoch);
        var cts = new CancellationTokenSource();
        lock (_ocrLock)
        {
            // Only cancel & detach previous CTS; each task owns & disposes its own CTS in finally to avoid cross-thread ObjectDisposedException.
            try { _ocrCts?.Cancel(); } catch { }
            _ocrCts = cts;
        }

        _ = Task.Run(() => RunOcrAndTranslateAsync(dialogueBmp, speakerBmp, profile, myEpoch, cts));
    }

    private bool IsOcrPipelineStillCurrent(long expectedEpoch, CancellationToken ct) =>
        !_disposed &&
        !ct.IsCancellationRequested &&
        Volatile.Read(ref _lifecycleEpoch) == expectedEpoch &&
        SessionState.CurrentViewMode == OverlayViewMode.TextDisguise &&
        SessionState.RunState == OverlayRunState.AttachedActive &&
        !_peekController.IsPeeking;

    private async Task RunOcrAndTranslateAsync(
        RoiFrameBitmap dialogueBmp,
        RoiFrameBitmap? speakerBmp,
        GameProfile profile,
        long expectedEpoch,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;

            IOcrEngine engine = _ocrEngineOverride
                ?? (profile.OcrEnginePreference == OcrEnginePreference.OnnxPpOcr ? _onnxOcr : _winRtOcr);

            var dlgInput = profile.OcrPreprocessMode == OcrPreprocessMode.None
                ? dialogueBmp
                : OcrImagePreprocessor.Apply(dialogueBmp, profile.OcrPreprocessMode, profile.OcrBinarizeThreshold);

            var dlgRes = await engine.RecognizeAsync(dlgInput, profile.OcrLanguage, ct).ConfigureAwait(false);
            if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;

            Interlocked.Increment(ref _ocrInvocationCount);

            if (!dlgRes.Succeeded)
            {
                Volatile.Write(ref _manualRescanBannerPending, 0);
                string warnMsg = dlgRes.Warning ?? "OCR 识别失败";
                _ = _dispatcher.BeginInvoke(() =>
                {
                    if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;
                    SetWarning("ocr", warnMsg);
                    if (_host is not null && _host.IsShowingDisguise)
                    {
                        _host.DisguiseView.SetStatusBanner(warnMsg, isError: true);
                    }
                });
                return;
            }

            lock (_ocrLock)
            {
                _recentOcrLatenciesMs.Add(dlgRes.ElapsedMs);
                if (_recentOcrLatenciesMs.Count > 100) _recentOcrLatenciesMs.RemoveAt(0);
            }

            string? speakerText = null;
            if (speakerBmp is not null)
            {
                var spkInput = profile.OcrPreprocessMode == OcrPreprocessMode.None
                    ? speakerBmp
                    : OcrImagePreprocessor.Apply(speakerBmp, profile.OcrPreprocessMode, profile.OcrBinarizeThreshold);
                var spkRes = await engine.RecognizeAsync(spkInput, profile.OcrLanguage, ct).ConfigureAwait(false);
                if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;
                if (spkRes.Succeeded && !string.IsNullOrWhiteSpace(spkRes.Text))
                {
                    speakerText = spkRes.Text;
                }
            }

            if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;

            var stabilized = _stabilizer.Process(
                dlgRes.Text,
                speakerText,
                _clock.ElapsedMilliseconds,
                stripControlSymbols: profile.StripOcrControlSymbols,
                customNoiseTerms: profile.OcrNoiseTerms);
            bool wasManualRescan = Interlocked.Exchange(ref _manualRescanBannerPending, 0) != 0;
            if (stabilized is null)
            {
                if (wasManualRescan)
                {
                    bool noTextRecognized = string.IsNullOrWhiteSpace(dlgRes.Text);
                    string bannerText = noTextRecognized
                        ? $"重扫完成（未识别到文字 · {dlgRes.ElapsedMs}ms）"
                        : $"重扫完成（台词未变化 · {dlgRes.ElapsedMs}ms）";
                    _ = _dispatcher.BeginInvoke(() =>
                    {
                        if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;
                        if (_host is not null && _host.IsShowingDisguise)
                        {
                            _host.DisguiseView.SetStatusBanner(bannerText);
                        }
                    });
                }
                return;
            }

            var tConfig = _currentSettings.EffectiveTranslationConfig;
            bool shouldTranslate = profile.TranslationMode != TranslationMode.OriginalOnly &&
                                   (_hasTranslationOverride || tConfig.Provider != TranslationProviderId.None);

            if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;

            var entry = _dialogueHistory.UpsertLatest(
                stabilized,
                translatedText: null,
                fromCache: false,
                ocrMs: dlgRes.ElapsedMs,
                translateMs: 0,
                errorNote: null);

            string engineBadge = string.IsNullOrWhiteSpace(dlgRes.ResolvedLanguageTag)
                ? dlgRes.EngineName
                : $"{dlgRes.EngineName} [{dlgRes.ResolvedLanguageTag}]";

            _ = _dispatcher.BeginInvoke(() =>
            {
                if (!IsOcrPipelineStillCurrent(expectedEpoch, ct)) return;
                ClearWarning("ocr");
                if (_host is not null && _host.IsShowingDisguise)
                {
                    _host.DisguiseView.UpdateDialogue(_dialogueHistory.Snapshot());
                    _host.DisguiseView.SetStatusBanner(
                        shouldTranslate
                            ? $"{engineBadge} {dlgRes.ElapsedMs}ms · 翻译中..."
                            : $"{engineBadge} {dlgRes.ElapsedMs}ms");
                }
                DialogueUpdated?.Invoke(entry);
            });

            if (shouldTranslate && IsOcrPipelineStillCurrent(expectedEpoch, ct))
            {
                var context = tConfig.UseContext
                    ? _dialogueHistory.GetRecentSourceContext(tConfig.ContextWindowSize, excludeSequenceId: entry.SequenceId)
                    : [];
                _translationCoordinator.Enqueue(new TranslationRequest(
                    entry.SequenceId,
                    entry.OriginalText,
                    entry.Speaker,
                    context,
                    tConfig,
                    profile.Glossary));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"OCR pipeline exception: {ex.Message}");
        }
        finally
        {
            lock (_ocrLock)
            {
                if (ReferenceEquals(_ocrCts, cts))
                {
                    _ocrCts = null;
                }
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private void OnTranslationCompleted(TranslationOutcome outcome)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            var updated = _dialogueHistory.UpdateTranslation(
                outcome.SequenceId,
                outcome.TranslatedText,
                outcome.FromCache,
                outcome.ElapsedMs,
                outcome.Succeeded ? null : outcome.ErrorMessage);

            if (_host is not null && _host.IsShowingDisguise)
            {
                _host.DisguiseView.UpdateDialogue(_dialogueHistory.Snapshot());
                if (outcome.Succeeded)
                {
                    if (outcome.UsedFallback && !string.IsNullOrWhiteSpace(outcome.FallbackNote))
                    {
                        Log.Add("Warn", outcome.FallbackNote);
                    }
                    string status = outcome.FromCache
                        ? "译文命中缓存 (0ms)"
                        : (outcome.UsedFallback
                            ? $"[Fallback] 备源翻译完成 ({outcome.ElapsedMs}ms)"
                            : $"翻译完成 ({outcome.ElapsedMs}ms)");
                    _host.DisguiseView.SetStatusBanner(status, isError: outcome.UsedFallback);
                }
                else
                {
                    _host.DisguiseView.SetStatusBanner(outcome.ErrorMessage ?? "翻译失败（已保留原文）", isError: true);
                }
            }

            if (outcome.FromCache)
            {
                CacheStatsChanged?.Invoke();
            }

            if (updated is not null)
            {
                DialogueUpdated?.Invoke(updated);
            }
        });
    }

    private void CancelInFlightOcr()
    {
        lock (_ocrLock)
        {
            try { _ocrCts?.Cancel(); } catch { }
            _ocrCts = null;
        }
    }

    public bool TeleportToNextCorner()
    {
        if (_host is null || SessionState.RunState != OverlayRunState.AttachedActive) return false;
        var bounds = _host.GetWindowBounds();
        var workArea = TargetWindowInspector.TryGetMonitorWorkArea(_host.TopHwnd);
        if (!bounds.HasValue || !workArea.HasValue) return false;

        var next = LayoutMath.ComputeNextCornerRect(bounds.Value, workArea.Value, marginPx: 12);
        _host.SetBounds(next);
        SaveCurrentModeBounds(next);
        Log.Add("Info", $"Teleported overlay to corner ({next.Left},{next.Top},{next.Width}x{next.Height}).");
        return true;
    }

    public bool MoveToNextMonitor()
    {
        if (_host is null || SessionState.RunState != OverlayRunState.AttachedActive) return false;
        var monitors = MonitorEnumerator.EnumerateMonitors();
        if (monitors.Count < 2)
        {
            Log.Add("Info", "MoveToNextMonitor skipped: single monitor detected.");
            return false;
        }

        var bounds = _host.GetWindowBounds();
        if (!bounds.HasValue) return false;

        var currentMonitor = MonitorEnumerator.TryGetMonitorForWindow(_host.TopHwnd);
        int currentIdx = currentMonitor is not null
            ? monitors.ToList().FindIndex(m => m.Handle == currentMonitor.Handle)
            : 0;
        if (currentIdx < 0) currentIdx = 0;

        var src = monitors[currentIdx];
        var dst = monitors[(currentIdx + 1) % monitors.Count];
        var moved = LayoutMath.MoveBetweenWorkAreas(bounds.Value, src.WorkArea, dst.WorkArea);
        _host.SetBounds(moved);
        var actual = _host.GetWindowBounds() ?? moved;
        SaveCurrentModeBounds(actual);
        Log.Add("Info", $"Moved overlay to monitor #{(currentIdx + 1) % monitors.Count + 1} ({actual.Left},{actual.Top}).");
        return true;
    }

    public byte StepNormalOpacity(int deltaPercent)
    {
        byte current = _activeProfile?.NormalAlpha ?? (byte)235;
        byte next = LayoutMath.StepAlpha(current, deltaPercent);
        if (_activeProfile is not null)
        {
            UpdateActiveProfile(p => p with { NormalAlpha = next });
        }
        else
        {
            _dodge.NormalAlpha = next;
            _dodge.Reset(next);
            _host?.SetAlpha(next);
        }
        return next;
    }

    public bool ExecuteGameAction(GameActionType action)
    {
        if (_attachedTarget is null || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return false;
        }

        GameActionBinding? binding = null;
        if (_activeProfile?.ActionBindings.TryGetValue(action, out var configured) == true)
        {
            binding = configured;
        }
        else if (GameEnginePresets.BuildBindings(GameEnginePreset.UniversalAdv).TryGetValue(action, out var fallback))
        {
            binding = fallback;
        }

        if (binding is null || binding.Kind == GameActionInputKind.Unbound)
        {
            return false;
        }

        var nativeClient = TargetWindowInspector.TryGetTargetNativeClientSize(_attachedTarget.Hwnd);
        bool ok = InputForwarder.ExecuteActionBinding(_attachedTarget.Hwnd, binding, nativeClient);
        if (ok && action == GameActionType.Next && SessionState.CurrentViewMode == OverlayViewMode.TextDisguise)
        {
            _roiSampler.NotifyAdvanceTriggered();
        }
        return ok;
    }

    public void RequestOpenControlCenter() => ControlCenterRequested?.Invoke();

    public void RequestOpenRoiCropEditor() => RoiCropRequested?.Invoke();

    public void SetClickThrough(bool enabled)
    {
        SessionState.ClickThroughEnabled = enabled;
        if (!enabled)
        {
            byte normalAlpha = _activeProfile?.NormalAlpha ?? (byte)235;
            _dodge.Reset(normalAlpha);
            _host?.SetAlpha(normalAlpha);
        }
        _host?.SetClickThrough(enabled);
        ClickThroughChanged?.Invoke(enabled);
    }

    public void ToggleClickThrough() => SetClickThrough(!SessionState.ClickThroughEnabled);

    public void ToggleTargetMute()
    {
        if (_attachedTarget is null) return;
        bool next = !_isMutedUi;
        if (TargetWindowStower.SetManualAudioMute(_attachedTarget.Pid, next, _journalPath, _audio))
        {
            _isMutedUi = next;
            _host?.Chrome.UpdateMuteVisual(next);
            MuteChanged?.Invoke(next);
        }
    }

    public bool EnterBossHidden()
    {
        if (_attachedTarget is null || !SessionState.TryEnterBossHidden()) return false;
        Interlocked.Increment(ref _lifecycleEpoch);
        Volatile.Write(ref _manualRescanBannerPending, 0);

        // Spec Section 3.2: immediately abort PeekVisual (preserving pre-Peek lock for restore),
        // stop ROI diff/OCR, cancel in-flight translations, schedule ONNX unload!
        var peekExit = _peekController.ExitPeek();
        _restoreClickThroughAfterBossPeek = peekExit.WasPeeking ? peekExit.RestoreClickThrough : null;
        _host?.Chrome.UpdatePeekVisual(false);
        _roiSampler.Disable();
        CancelInFlightOcr();
        _translationCoordinator.CancelInFlight();
        _onnxOcr.ScheduleIdleUnload();

        if (_activeProfile?.ActionBindings.TryGetValue(GameActionType.BossPauseKey, out var pauseBinding) == true &&
            pauseBinding.Kind != GameActionInputKind.Unbound)
        {
            var nativeClient = TargetWindowInspector.TryGetTargetNativeClientSize(_attachedTarget.Hwnd);
            InputForwarder.ExecuteActionBinding(_attachedTarget.Hwnd, pauseBinding, nativeClient);
        }

        _wgc.Pause();
        _runtimeTimer?.Stop();
        _host?.SetVisible(false);

        bool hideTarget = _activeProfile?.BossKeyHideTargetWindow
            ?? (SessionState.CurrentStowStrategy != StowStrategy.KeepInPlace);

        _preBossState = TargetWindowStower.EnterBossHidden(
            _attachedTarget.Hwnd,
            SessionState.CurrentStowStrategy,
            hideTargetWindow: hideTarget,
            useMinimizeFallback: false,
            _journalPath,
            _audio);

        RunStateChanged?.Invoke(SessionState.RunState);
        Log.Add("Info", "Entered BossHidden (WGC/OCR paused, translations cancelled, overlay hidden, target hidden/muted per matrix).");
        return true;
    }

    public async Task<bool> ExitBossHiddenAsync()
    {
        var target = _attachedTarget;
        var preBoss = _preBossState;
        if (target is null || preBoss is null || !SessionState.TryExitBossHidden()) return false;
        long myEpoch = Interlocked.Increment(ref _lifecycleEpoch);

        if (!TargetWindowInspector.IsWindowValid(target.Hwnd))
        {
            Log.Add("Info", "Target window exited while BossHidden; auto-detaching and cleaning journal.");
            DetachAndRestore();
            return false;
        }

        var unboss = TargetWindowStower.ExitBossHidden(
            target.Hwnd,
            SessionState.CurrentStowStrategy,
            DefaultOffscreenOrigin,
            preBoss,
            _journalPath,
            _audio);
        _preBossState = null;

        _isMutedUi = _audio.TryGetProcessAudioState(target.Pid).IsMuted;
        _host?.Chrome.UpdateMuteVisual(_isMutedUi);

        if (unboss.TargetManuallySurfaced)
        {
            SetWarning("unboss", "检测到老板键期间目标窗口已被手动唤出，已保持前台可见");
        }
        else
        {
            ClearWarning("unboss");
        }

        (long? FirstFrameMs, bool TimedOut, WgcBorderlessStatus? Status) resume;
        try
        {
            resume = await _wgc.ResumeAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"WGC resume failed after BossHidden (target may have closed): {ex.Message}");
            if (!_disposed && Volatile.Read(ref _lifecycleEpoch) == myEpoch)
            {
                DetachAndRestore();
            }
            return false;
        }

        if (_disposed || Volatile.Read(ref _lifecycleEpoch) != myEpoch || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return false;
        }

        if (resume.TimedOut)
        {
            SetWarning("unboss", "老板键恢复后 WGC 首帧超时（目标窗口可能处于不可捕获态）");
        }

        if (SessionState.CurrentViewMode == OverlayViewMode.TextDisguise && _host is not null && _activeProfile?.DialogueRoi is { } roi)
        {
            _onnxOcr.CancelIdleUnload();
            _host.SetDisplaySurfaceMode(showDisguise: true);
            if (_activeProfile.ModeBounds.TryGetValue(OverlayViewMode.TextDisguise, out var savedDisguise))
            {
                _host.SetBounds(ClampBoundsToActiveMonitors(savedDisguise));
            }
            if (_restoreClickThroughAfterBossPeek is { } restoreCt)
            {
                SetClickThrough(restoreCt);
            }
            _roiSampler.Enable(_host.Renderer.Device, roi, _activeProfile.SpeakerRoi, OnStableRoiCaptured);
            _roiSampler.RequestForceSample();
        }
        _restoreClickThroughAfterBossPeek = null;

        _topmostGuard.ResetBackoff();
        _host?.SetVisible(true);
        _runtimeTimer?.Start();
        RunStateChanged?.Invoke(SessionState.RunState);
        Log.Add("Info", $"Exited BossHidden (WGC resumeFirstFrameMs={resume.FirstFrameMs}, timedOut={resume.TimedOut}).");
        return true;
    }

    public async Task ToggleBossHiddenAsync()
    {
        if (SessionState.RunState == OverlayRunState.BossHidden)
        {
            await ExitBossHiddenAsync();
        }
        else if (SessionState.RunState == OverlayRunState.AttachedActive)
        {
            EnterBossHidden();
        }
    }

    public async Task ExitBossHiddenSafeAsync()
    {
        try
        {
            await ExitBossHiddenAsync();
        }
        catch (Exception ex)
        {
            Log.Add("Error", $"Unhandled exception in ExitBossHiddenAsync: {ex.Message}");
        }
    }

    private async Task RunGuardedAsync(Func<Task> action, string opName)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Add("Error", $"Unhandled exception in {opName}: {ex.Message}");
        }
    }

    public RestoreReport DetachAndRestore()
    {
        Interlocked.Increment(ref _lifecycleEpoch);
        Volatile.Write(ref _manualRescanBannerPending, 0);
        RestoreReport report;
        try
        {
            var peekExit = _peekController.ExitPeek();
            _restoreClickThroughAfterBossPeek = null;
            _pendingModeAfterRoiCrop = null;
            _roiSampler.Disable();
            CancelInFlightOcr();
            _translationCoordinator.CancelInFlight();
            _onnxOcr.ScheduleIdleUnload();

            if (_host is not null && _activeProfile is not null && !peekExit.WasPeeking)
            {
                var bounds = _host.GetWindowBounds();
                if (bounds.HasValue)
                {
                    SaveCurrentModeBounds(bounds.Value);
                }
            }

            try { _runtimeTimer?.Stop(); } catch { }
            try { _hotkeys.UnregisterAll(); } catch { }
            try { _wgc.Pause(); } catch { }

            if (_host is not null)
            {
                try { UnwireHostEvents(_host); } catch { }
                try { _host.SetDisplaySurfaceMode(showDisguise: false); } catch { }
                try { _host.Renderer.SetCropRect(null); } catch { }
                try { _host.Renderer.SetDesaturation(0f); } catch { }
                try { _host.Renderer.SetDimming(0f); } catch { }
                try { _host.Renderer.SetPrivacyBlur(0f); } catch { }
                try { _host.SetClickThrough(false); } catch { }
                try { _host.SetVisible(false); } catch { }
            }

            FlushActiveTranslationCache();
            lock (_cacheIoLock)
            {
                lock (_cachePersistLock)
                {
                    _cacheGeneration++;
                    if (!_cacheTimerDisposed)
                    {
                        _cacheFlushTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    }
                    _loadedCacheProfileKey = null;
                    _translationCacheDirty = false;
                    _translationCoordinator.LoadCacheSnapshot([]);
                }
            }

            _attachedTarget = null;
            _activeProfile = null;
            _preBossState = null;
            _lastHotkeyResults = [];
            ClearSessionWarnings();
            PublishWarnings(); // M2 minor #6: notify WarningChanged subscribers on detach while preserving startup store warnings.
            SessionState.MarkDetached();
            try { RunStateChanged?.Invoke(OverlayRunState.Detached); } catch { }
            try { ProfileChanged?.Invoke(null); } catch { }
            try { ViewModeChanged?.Invoke(OverlayViewMode.FullVisual); } catch { }
            try { TargetVolumeChanged?.Invoke(null); } catch { }
            try { CacheStatsChanged?.Invoke(); } catch { }
        }
        finally
        {
            report = RecoverFromJournal();
        }

        return report;
    }

    private void ClearSessionWarnings()
    {
        _warnings.Clear("stow");
        _warnings.Clear("borderless");
        _warnings.Clear("hotkey");
        _warnings.Clear("wda");
        _warnings.Clear("ocr");
        _warnings.Clear("topmost");
        _warnings.Clear("unboss");
        _warnings.Clear("keep-in-place");
        _warnings.Clear("uipi");
    }

    private void ApplyExcludeFromCaptureLocked(bool exclude)
    {
        if (_host is null) return;
        var (ok, err) = _host.SetExcludeFromCapture(exclude);
        if (exclude && !ok)
        {
            _warnings.Set("wda", $"防录屏 API 返回失败 (Win32 err {err})");
        }
        else
        {
            _warnings.Clear("wda");
        }
    }

    private void UpdateKeepInPlaceWarningLocked()
    {
        if (_activeProfile is not null &&
            _activeProfile.StowStrategy == StowStrategy.KeepInPlace &&
            !_activeProfile.BossKeyHideTargetWindow)
        {
            _warnings.Set("keep-in-place", "KeepInPlace 策略下老板键默认不隐藏原游戏窗，请注意防暴露风险");
        }
        else
        {
            _warnings.Clear("keep-in-place");
        }
    }

    private void SaveCurrentModeBounds(PixelRect bounds)
    {
        if (_activeProfile is null) return;
        var updated = new Dictionary<OverlayViewMode, PixelRect>(_activeProfile.ModeBounds)
        {
            [SessionState.CurrentViewMode] = bounds,
        };
        _activeProfile = _activeProfile with { ModeBounds = updated };
        TryPersistActiveProfile();
    }

    private void TryPersistActiveProfile()
    {
        if (_activeProfile is null) return;
        try
        {
            _profileStore.UpsertAndSave(_activeProfile);
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"Failed to persist profile: {ex.Message}");
        }
    }

    private static PixelRect ClampBoundsToActiveMonitors(PixelRect bounds)
    {
        var monitors = MonitorEnumerator.EnumerateMonitors();
        if (monitors.Count == 0)
        {
            return bounds;
        }

        MonitorWorkAreaInfo? best = null;
        long bestOverlap = -1;
        foreach (var m in monitors)
        {
            int interW = Math.Max(0, Math.Min(bounds.Right, m.WorkArea.Right) - Math.Max(bounds.Left, m.WorkArea.Left));
            int interH = Math.Max(0, Math.Min(bounds.Bottom, m.WorkArea.Bottom) - Math.Max(bounds.Top, m.WorkArea.Top));
            long area = (long)interW * interH;
            if (area > bestOverlap)
            {
                bestOverlap = area;
                best = m;
            }
        }

        var chosen = bestOverlap > 0 && best is not null
            ? best
            : (monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]);

        return LayoutMath.ClampToWorkArea(bounds, chosen.WorkArea);
    }

    private void OnCapturedTargetClosed()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || SessionState.RunState == OverlayRunState.Detached) return;
            Log.Add("Info", "Captured target window closed; auto-detaching and cleaning journal.");
            DetachAndRestore();
        });
    }

    private void StartRuntimeTimer()
    {
        _runtimeTimer?.Stop();
        _lastFgHwnd = TargetWindowInspector.GetForegroundWindowHandle();
        _nextTopmostTickMs = _clock.ElapsedMilliseconds + 750;

        _runtimeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => OnRuntimeTick(), _dispatcher);
        _runtimeTimer.Start();
    }

    private void OnRuntimeTick()
    {
        if (_disposed || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        if (SessionState.ClickThroughEnabled)
        {
            var ovRect = TargetWindowInspector.TryGetWindowRect(_host.TopHwnd);
            if (ovRect is { } rc)
            {
                var cursor = TargetWindowInspector.GetCursorProbeState();
                bool dodge = CursorDodgePolicy.ShouldDodgeCursor(
                    cursor.Position, rc, marginPx: 16, clickThroughEnabled: true, cursor.IsVisible, cursor.ClipCursorRect);
                byte? nextAlpha = _dodge.Step(dodge);
                if (nextAlpha.HasValue)
                {
                    _host.SetAlpha(nextAlpha.Value);
                }
            }
        }

        long nowMs = _clock.ElapsedMilliseconds;
        long fgHwnd = TargetWindowInspector.GetForegroundWindowHandle();
        if (fgHwnd != _lastFgHwnd)
        {
            _lastFgHwnd = fgHwnd;
            string fgClass = TargetWindowInspector.GetWindowClassNamePublic(fgHwnd);
            var decision = _topmostGuard.OnForegroundChanged(fgHwnd, fgClass, _host.TopHwnd, nowMs);
            if (decision.ShouldAssertTopmost)
            {
                long seq = SessionState.BeginFocusOperation();
                if (SessionState.IsLatestFocusSeq(seq))
                {
                    OverlayHostInterop.AssertTopmostNoActivate(_host.TopHwnd);
                }
            }
            _nextTopmostTickMs = nowMs + decision.NextCheckDelayMs;
        }
        else if (nowMs >= _nextTopmostTickMs)
        {
            bool occluded = OverlayHostInterop.IsWindowOccludedByNonTransient(_host.TopHwnd);
            var decision = _topmostGuard.OnTick(occluded, nowMs);
            if (decision.ShouldAssertTopmost)
            {
                OverlayHostInterop.AssertTopmostNoActivate(_host.TopHwnd);
            }
            if (!string.IsNullOrWhiteSpace(decision.Warning))
            {
                SetWarning("topmost", decision.Warning);
            }
            else if (!occluded && !decision.IsBackedOff)
            {
                ClearWarning("topmost");
            }
            _nextTopmostTickMs = nowMs + decision.NextCheckDelayMs;
        }
    }

    private void OnHotkeyPressed(int hotkeyId)
    {
        if (!_hotkeys.TryResolveWmHotkey(hotkeyId, out var action)) return;

        switch (action)
        {
            case HotkeyAction.BossKey:
                _ = RunGuardedAsync(ToggleBossHiddenAsync, nameof(ToggleBossHiddenAsync));
                break;
            case HotkeyAction.ToggleClickThrough:
                ToggleClickThrough();
                break;
            case HotkeyAction.AdvanceNext:
                ExecuteGameAction(GameActionType.Next);
                break;
            case HotkeyAction.BacklogUp:
                ExecuteGameAction(GameActionType.BacklogUp);
                break;
            case HotkeyAction.BacklogDown:
                ExecuteGameAction(GameActionType.BacklogDown);
                break;
            case HotkeyAction.EmergencyRestore:
                DetachAndRestore();
                break;
            case HotkeyAction.ToggleCropStrip:
                ToggleCropStripViewMode();
                break;
            case HotkeyAction.NextCorner:
                TeleportToNextCorner();
                break;
            case HotkeyAction.NextMonitor:
                MoveToNextMonitor();
                break;
            case HotkeyAction.AutoToggle:
                ExecuteGameAction(GameActionType.Auto);
                break;
            case HotkeyAction.SkipToggle:
                ExecuteGameAction(GameActionType.Skip);
                break;
            case HotkeyAction.HideGameUi:
                ExecuteGameAction(GameActionType.HideGameUi);
                break;
            case HotkeyAction.OpacityUp:
                StepNormalOpacity(+10);
                break;
            case HotkeyAction.OpacityDown:
                StepNormalOpacity(-10);
                break;
            case HotkeyAction.ToggleTextDisguise:
                ToggleTextDisguiseViewMode();
                break;
            case HotkeyAction.PeekVisual:
                TogglePeekVisual();
                break;
            case HotkeyAction.CycleDisguiseSkin:
                CycleDisguiseSkin();
                break;
            case HotkeyAction.ForceOcrRescan:
                ForceOcrRescan();
                break;
        }
    }

    public PixelPoint? MapStagePointToTargetClient(PixelPoint stagePt)
    {
        if (_attachedTarget is null || _host is null) return null;

        NormalizedRect? activeCrop = SessionState.CurrentViewMode == OverlayViewMode.CroppedStrip && !_peekController.IsPeeking
            ? _activeProfile?.DialogueRoi
            : null;

        var capturedSize = _host.Renderer.LastSourceSize;
        var rects = TargetWindowInspector.TryGetDwmFrameAndClientScreenRects(_attachedTarget.Hwnd);
        var nativeClientSize = TargetWindowInspector.TryGetTargetNativeClientSize(_attachedTarget.Hwnd);
        if (rects is { } r && capturedSize.Width > 1 && capturedSize.Height > 1)
        {
            return CoordinateMapper.MapStageToWindowClient(
                stagePt.X, stagePt.Y, _host.StageSize, capturedSize,
                r.FrameScreenRect, r.ClientScreenRect, activeCrop, nativeClientSize);
        }

        var clientSize = nativeClientSize ?? TargetWindowInspector.TryGetClientSize(_attachedTarget.Hwnd);
        return clientSize is { } cs
            ? CoordinateMapper.MapOverlayToTargetClient(stagePt.X, stagePt.Y, _host.StageSize, cs, activeCrop)
            : null;
    }

    public void ForwardStageLeftClick(PixelPoint stagePt) => OnStageLeftClicked(stagePt);

    private void OnStageLeftClicked(PixelPoint stagePt)
    {
        if (_attachedTarget is null || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        var mapped = MapStagePointToTargetClient(stagePt);
        if (mapped is { } targetPt)
        {
            InputForwarder.SendPostMessageClick(_attachedTarget.Hwnd, targetPt);
        }

        if (_peekController.OnStageClickWhilePeeking(out bool shouldAutoReturn) && shouldAutoReturn)
        {
            long epoch = _peekController.PeekEpoch;
            _ = Task.Delay(150).ContinueWith(_ =>
            {
                if (_disposed) return;
                _dispatcher.BeginInvoke(() =>
                {
                    if (_disposed || !_peekController.IsCurrentEpoch(epoch) || SessionState.RunState != OverlayRunState.AttachedActive)
                    {
                        return;
                    }
                    ExitPeekToTextDisguise();
                });
            }, TaskScheduler.Default);
        }
    }

    private void OnStageMouseWheeled(PixelPoint stagePt, int delta)
    {
        if (_attachedTarget is null || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        var mapped = MapStagePointToTargetClient(stagePt);
        if (mapped is { } targetPt)
        {
            InputForwarder.SendPostMessageWheel(_attachedTarget.Hwnd, targetPt, delta);
        }
    }

    private void OnHostBoundsCommitted(PixelRect bounds)
    {
        if (!_peekController.IsPeeking)
        {
            SaveCurrentModeBounds(bounds);
        }
    }

    private void OnChromeCropToggled() => ToggleCropStripViewMode();
    private void OnChromeDisguiseToggled() => ToggleTextDisguiseViewMode();
    private void OnChromePeekRequested() => TogglePeekVisual();
    private void OnChromeControlCenterRequested() => RequestOpenControlCenter();
    private void OnChromeBossKeyRequested() => EnterBossHidden();
    private void OnChromeDetachRequested() => DetachAndRestore();
    private void OnDisguiseAdvanceRequested() => ExecuteGameAction(GameActionType.Next);
    private void OnDisguiseCycleSkinRequested() => CycleDisguiseSkin();
    private void OnDisguiseForceRescanRequested() => ForceOcrRescan();
    private void OnDisguiseRetranslateRequested(long sequenceId) => ForceRetranslateEntry(sequenceId);
    private void OnDisguiseAddGlossaryRequested(string source, string suggestedTarget)
    {
        _host?.DisguiseView.SetStatusBanner($"请在控制中心确认术语译名：{source}");
        QuickGlossaryAddRequested?.Invoke(source, suggestedTarget);
    }

    private void EnsureDisguiseEventsWired(NativeOverlayWindowHost host)
    {
        if (_disguiseEventsWired) return;
        host.DisguiseView.PeekRequested += OnChromePeekRequested;
        host.DisguiseView.AdvanceRequested += OnDisguiseAdvanceRequested;
        host.DisguiseView.ControlCenterRequested += OnChromeControlCenterRequested;
        host.DisguiseView.CycleSkinRequested += OnDisguiseCycleSkinRequested;
        host.DisguiseView.ForceRescanRequested += OnDisguiseForceRescanRequested;
        host.DisguiseView.RetranslateRequested += OnDisguiseRetranslateRequested;
        host.DisguiseView.AddGlossaryRequested += OnDisguiseAddGlossaryRequested;
        _disguiseEventsWired = true;
    }

    private void WireHostEvents(NativeOverlayWindowHost host)
    {
        host.HotkeyPressed += OnHotkeyPressed;
        host.StageLeftClicked += OnStageLeftClicked;
        host.StageMouseWheeled += OnStageMouseWheeled;
        host.BoundsCommitted += OnHostBoundsCommitted;
        host.Chrome.CropToggled += OnChromeCropToggled;
        host.Chrome.DisguiseToggled += OnChromeDisguiseToggled;
        host.Chrome.PeekRequested += OnChromePeekRequested;
        host.Chrome.ControlCenterRequested += OnChromeControlCenterRequested;
        host.Chrome.LockToggled += ToggleClickThrough;
        host.Chrome.MuteToggled += ToggleTargetMute;
        host.Chrome.BossKeyRequested += OnChromeBossKeyRequested;
        host.Chrome.DetachRequested += OnChromeDetachRequested;
    }

    private void UnwireHostEvents(NativeOverlayWindowHost host)
    {
        host.HotkeyPressed -= OnHotkeyPressed;
        host.StageLeftClicked -= OnStageLeftClicked;
        host.StageMouseWheeled -= OnStageMouseWheeled;
        host.BoundsCommitted -= OnHostBoundsCommitted;
        host.Chrome.CropToggled -= OnChromeCropToggled;
        host.Chrome.DisguiseToggled -= OnChromeDisguiseToggled;
        host.Chrome.PeekRequested -= OnChromePeekRequested;
        host.Chrome.ControlCenterRequested -= OnChromeControlCenterRequested;
        host.Chrome.LockToggled -= ToggleClickThrough;
        host.Chrome.MuteToggled -= ToggleTargetMute;
        host.Chrome.BossKeyRequested -= OnChromeBossKeyRequested;
        host.Chrome.DetachRequested -= OnChromeDetachRequested;
        if (_disguiseEventsWired)
        {
            host.DisguiseView.PeekRequested -= OnChromePeekRequested;
            host.DisguiseView.AdvanceRequested -= OnDisguiseAdvanceRequested;
            host.DisguiseView.ControlCenterRequested -= OnChromeControlCenterRequested;
            host.DisguiseView.CycleSkinRequested -= OnDisguiseCycleSkinRequested;
            host.DisguiseView.ForceRescanRequested -= OnDisguiseForceRescanRequested;
            host.DisguiseView.RetranslateRequested -= OnDisguiseRetranslateRequested;
            host.DisguiseView.AddGlossaryRequested -= OnDisguiseAddGlossaryRequested;
            _disguiseEventsWired = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wgc.TargetClosed -= OnCapturedTargetClosed;
        _translationCoordinator.Completed -= OnTranslationCompleted;
        _translationCoordinator.CacheMutated -= OnTranslationCacheMutated;
        // DetachAndRestore() stops WGC/OCR/translation and flushes any dirty translation cache
        // while _cacheFlushTimer is still alive, preventing timer disposal races or skipped detach.
        try { DetachAndRestore(); } catch { }
        lock (_cachePersistLock)
        {
            _cacheTimerDisposed = true;
            try { _cacheFlushTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }
        try
        {
            using var timerDone = new ManualResetEvent(false);
            if (_cacheFlushTimer.Dispose(timerDone))
            {
                timerDone.WaitOne(2000);
            }
        }
        catch { }
        _roiSampler.Dispose();
        _translationCoordinator.Dispose();
        _translationFactory.Dispose();
        _onnxOcr.Dispose();
        _hotkeys.Dispose();
        _wgc.Dispose();
    }
}
