using System.Diagnostics;
using System.Threading.Channels;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Ocr;

namespace GhostGal.Core.Translation;

/// <summary>
/// Single-slot latest-wins async translation coordinator (BoundedCapacity=1, DropOldest)
/// paired with an independent manual-retranslate lane so right-clicking an older history line
/// never cancels live OCR dialogue translation. Provider-tagged backends prevent cross-provider
/// endpoint/API-key mismatches during live config changes.
/// </summary>
public sealed class TranslationCoordinator : IDisposable
{
    private sealed record QueuedTranslation(long Generation, TranslationRequest Request, bool BypassCache);
    private sealed record TaggedBackend(TranslationProviderId? ProviderId, ITranslationBackend Backend);

    private readonly Channel<QueuedTranslation> _channel;
    private readonly LruTranslationCache _cache;
    private readonly object _ctsLock = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;

    private TaggedBackend _primary;
    private TaggedBackend? _fallback;
    private CancellationTokenSource? _inFlightCts;
    private CancellationTokenSource? _manualCts;
    private long _generation;
    private long _manualGeneration;
    private bool _disposed;

    public event Action<TranslationOutcome>? Completed;
    public event Action? CacheMutated;

    public int CacheEntryCount => _cache.Count;
    public long CacheHitCount => _cache.HitCount;

    public TranslationCoordinator(
        ITranslationBackend backend,
        int cacheCapacity = 512,
        TranslationProviderId? providerId = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _primary = new TaggedBackend(providerId, backend);
        _cache = new LruTranslationCache(cacheCapacity);
        _channel = Channel.CreateBounded<QueuedTranslation>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _workerTask = Task.Run(WorkerLoopAsync);
    }

    public void UpdateBackend(ITranslationBackend backend, TranslationProviderId? providerId = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        Volatile.Write(ref _primary, new TaggedBackend(providerId, backend));
    }

    public void UpdateFallbackBackend(ITranslationBackend? fallbackBackend, TranslationProviderId? providerId = null) =>
        Volatile.Write(ref _fallback, fallbackBackend is null ? null : new TaggedBackend(providerId, fallbackBackend));

    public void ClearCache()
    {
        _cache.Clear();
        CacheMutated?.Invoke();
    }

    public IReadOnlyList<KeyValuePair<string, string>> ExportCacheSnapshot() => _cache.ExportSnapshot();

    public void LoadCacheSnapshot(IEnumerable<KeyValuePair<string, string>> entries)
    {
        _cache.Clear();
        _cache.ImportSnapshot(entries);
    }

    public void Enqueue(TranslationRequest request, bool bypassCache = false)
    {
        if (_disposed) return;

        long gen;
        lock (_ctsLock)
        {
            gen = Interlocked.Increment(ref _generation);
            try { _inFlightCts?.Cancel(); } catch { }
        }
        _channel.Writer.TryWrite(new QueuedTranslation(gen, request, bypassCache));
    }

    /// <summary>
    /// Runs a manual retranslation for an existing history line independently of the live
    /// OCR slot so it never cancels an active live dialogue translation (and vice versa).
    /// Still cancelled immediately on Boss Key, Detach, or Dispose.
    /// </summary>
    public void EnqueueManualRetranslate(TranslationRequest request)
    {
        if (_disposed) return;
        long manualGen;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        lock (_ctsLock)
        {
            if (_disposed)
            {
                cts.Dispose();
                return;
            }
            manualGen = Interlocked.Increment(ref _manualGeneration);
            try { _manualCts?.Cancel(); } catch { }
            _manualCts = cts;
        }

        _ = Task.Run(() => ProcessManualRetranslateAsync(manualGen, request, cts));
    }

    public void CancelInFlight()
    {
        lock (_ctsLock)
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Increment(ref _manualGeneration);
            try { _inFlightCts?.Cancel(); } catch { }
            try { _manualCts?.Cancel(); } catch { }
        }
        while (_channel.Reader.TryRead(out _)) { }
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out var item))
                {
                    await ProcessSingleAsync(item).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessManualRetranslateAsync(long manualGen, TranslationRequest request, CancellationTokenSource manualCts)
    {
        var cfg = request.Config.Normalize();
        manualCts.CancelAfter(cfg.TimeoutMs);
        string cacheKey = BuildCacheKey(cfg, request);

        var sw = Stopwatch.StartNew();
        try
        {
            var primary = Volatile.Read(ref _primary);
            if (primary.ProviderId is not null && primary.ProviderId != cfg.Provider)
            {
                return;
            }

            string translated = await primary.Backend.TranslateAsync(request, manualCts.Token).ConfigureAwait(false);
            sw.Stop();
            if (Volatile.Read(ref _manualGeneration) == manualGen && !manualCts.IsCancellationRequested)
            {
                if (!string.IsNullOrWhiteSpace(translated))
                {
                    _cache.Put(cacheKey, translated);
                    CacheMutated?.Invoke();
                }
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, translated, Succeeded: true, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: null));
            }
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested || Volatile.Read(ref _manualGeneration) != manualGen)
        {
        }
        catch (Exception primaryEx)
        {
            var fallback = Volatile.Read(ref _fallback);
            bool canFallback = primaryEx is not OperationCanceledException || manualCts.IsCancellationRequested;
            if (canFallback &&
                fallback is not null &&
                cfg.FallbackProvider != TranslationProviderId.None &&
                (fallback.ProviderId is null || fallback.ProviderId == cfg.FallbackProvider) &&
                !_shutdownCts.IsCancellationRequested &&
                Volatile.Read(ref _manualGeneration) == manualGen)
            {
                using var fbCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
                fbCts.CancelAfter(cfg.TimeoutMs);
                lock (_ctsLock)
                {
                    if (_disposed || Volatile.Read(ref _manualGeneration) != manualGen) return;
                    _manualCts = fbCts;
                }

                try
                {
                    var fbReq = request with { Config = cfg.BuildFallbackConfig() };
                    string fbText = await fallback.Backend.TranslateAsync(fbReq, fbCts.Token).ConfigureAwait(false);
                    sw.Stop();
                    if (Volatile.Read(ref _manualGeneration) == manualGen && !fbCts.IsCancellationRequested)
                    {
                        Completed?.Invoke(new TranslationOutcome(
                            request.SequenceId, request.SourceText, fbText, Succeeded: true, FromCache: false,
                            ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: null, UsedFallback: true,
                            FallbackNote: PathSanitizer.SanitizeText($"主源失败已切换 {cfg.FallbackProvider}: {primaryEx.Message}")));
                    }
                    return;
                }
                catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested || Volatile.Read(ref _manualGeneration) != manualGen)
                {
                    return;
                }
                catch (Exception fbEx)
                {
                    sw.Stop();
                    if (Volatile.Read(ref _manualGeneration) == manualGen)
                    {
                        Completed?.Invoke(new TranslationOutcome(
                            request.SequenceId, request.SourceText, null, Succeeded: false, FromCache: false,
                            ElapsedMs: sw.ElapsedMilliseconds,
                            ErrorMessage: PathSanitizer.SanitizeText($"{primaryEx.Message} | 备源({cfg.FallbackProvider})亦失败: {fbEx.Message}")));
                    }
                    return;
                }
                finally
                {
                    lock (_ctsLock)
                    {
                        if (ReferenceEquals(_manualCts, fbCts)) _manualCts = null;
                    }
                }
            }

            if (primaryEx is OperationCanceledException && !manualCts.IsCancellationRequested)
            {
                return;
            }

            sw.Stop();
            if (Volatile.Read(ref _manualGeneration) == manualGen)
            {
                string errMsg = primaryEx is OperationCanceledException
                    ? $"翻译请求超时（>{cfg.TimeoutMs}ms）"
                    : PathSanitizer.SanitizeText(primaryEx.Message);
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, null, Succeeded: false, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: errMsg));
            }
        }
        finally
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_manualCts, manualCts)) _manualCts = null;
            }
            manualCts.Dispose();
        }
    }

    private async Task ProcessSingleAsync(QueuedTranslation item)
    {
        var request = item.Request;
        if (Volatile.Read(ref _generation) != item.Generation)
        {
            return;
        }

        var cfg = request.Config.Normalize();
        string cacheKey = BuildCacheKey(cfg, request);

        if (!item.BypassCache && _cache.TryGet(cacheKey, out string cached))
        {
            if (Volatile.Read(ref _generation) == item.Generation)
            {
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, cached, Succeeded: true, FromCache: true, ElapsedMs: 0, ErrorMessage: null));
            }
            return;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        linkedCts.CancelAfter(cfg.TimeoutMs);
        lock (_ctsLock)
        {
            if (_disposed || Volatile.Read(ref _generation) != item.Generation)
            {
                return;
            }
            _inFlightCts = linkedCts;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var primary = Volatile.Read(ref _primary);
            if (primary.ProviderId is not null && primary.ProviderId != cfg.Provider)
            {
                return;
            }

            string translated = await primary.Backend.TranslateAsync(request, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (Volatile.Read(ref _generation) == item.Generation && !linkedCts.IsCancellationRequested)
            {
                if (!string.IsNullOrWhiteSpace(translated))
                {
                    _cache.Put(cacheKey, translated);
                    CacheMutated?.Invoke();
                }
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, translated, Succeeded: true, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: null));
            }
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested || Volatile.Read(ref _generation) != item.Generation)
        {
        }
        catch (Exception primaryEx)
        {
            // Do not fall back on an unexplained provider-internal cancellation (only timeout or non-cancel failure).
            if (primaryEx is OperationCanceledException && !linkedCts.IsCancellationRequested)
            {
                return;
            }

            var fallback = Volatile.Read(ref _fallback);
            bool canFallback = fallback is not null &&
                               cfg.FallbackProvider != TranslationProviderId.None &&
                               (fallback.ProviderId is null || fallback.ProviderId == cfg.FallbackProvider) &&
                               !_shutdownCts.IsCancellationRequested &&
                               Volatile.Read(ref _generation) == item.Generation;
            if (canFallback)
            {
                using var fbCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
                fbCts.CancelAfter(cfg.TimeoutMs);
                lock (_ctsLock)
                {
                    if (_disposed || Volatile.Read(ref _generation) != item.Generation)
                    {
                        return;
                    }
                    _inFlightCts = fbCts;
                }

                try
                {
                    var fbReq = request with { Config = cfg.BuildFallbackConfig() };
                    string fbText = await fallback!.Backend.TranslateAsync(fbReq, fbCts.Token).ConfigureAwait(false);
                    sw.Stop();
                    if (Volatile.Read(ref _generation) == item.Generation && !fbCts.IsCancellationRequested)
                    {
                        // Do NOT cache fallback result under primary cache key to avoid poisoning primary cache.
                        Completed?.Invoke(new TranslationOutcome(
                            request.SequenceId,
                            request.SourceText,
                            fbText,
                            Succeeded: true,
                            FromCache: false,
                            ElapsedMs: sw.ElapsedMilliseconds,
                            ErrorMessage: null,
                            UsedFallback: true,
                            FallbackNote: PathSanitizer.SanitizeText($"主源失败已切换 {cfg.FallbackProvider}: {primaryEx.Message}")));
                    }
                    return;
                }
                catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested || Volatile.Read(ref _generation) != item.Generation)
                {
                    return;
                }
                catch (Exception fbEx)
                {
                    sw.Stop();
                    if (Volatile.Read(ref _generation) == item.Generation)
                    {
                        Completed?.Invoke(new TranslationOutcome(
                            request.SequenceId,
                            request.SourceText,
                            null,
                            Succeeded: false,
                            FromCache: false,
                            ElapsedMs: sw.ElapsedMilliseconds,
                            ErrorMessage: PathSanitizer.SanitizeText($"{primaryEx.Message} | 备源({cfg.FallbackProvider})亦失败: {fbEx.Message}")));
                    }
                    return;
                }
                finally
                {
                    lock (_ctsLock)
                    {
                        if (ReferenceEquals(_inFlightCts, fbCts))
                        {
                            _inFlightCts = null;
                        }
                    }
                }
            }

            sw.Stop();
            if (Volatile.Read(ref _generation) == item.Generation)
            {
                string errMsg = primaryEx is OperationCanceledException
                    ? $"翻译请求超时（>{cfg.TimeoutMs}ms）"
                    : PathSanitizer.SanitizeText(primaryEx.Message);
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, null, Succeeded: false, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: errMsg));
            }
        }
        finally
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_inFlightCts, linkedCts))
                {
                    _inFlightCts = null;
                }
            }
        }
    }

    private static string BuildCacheKey(TranslationProviderConfig cfg, TranslationRequest request) =>
        TranslationCacheKey.Compute(
            cfg.Provider.ToString(),
            cfg.ModelId,
            cfg.PromptVersion,
            cfg.SourceLang,
            cfg.TargetLang,
            request.SourceText,
            request.RecentContext,
            cfg.UseContext,
            cfg.CustomSystemPrompt,
            request.Glossary);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        lock (_ctsLock)
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Increment(ref _manualGeneration);
            try { _inFlightCts?.Cancel(); } catch { }
            try { _manualCts?.Cancel(); } catch { }
        }
        try { _shutdownCts.Cancel(); } catch { }
        try { _workerTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _shutdownCts.Dispose();
    }
}
