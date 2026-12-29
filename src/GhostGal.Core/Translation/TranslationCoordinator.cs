using System.Diagnostics;
using System.Threading.Channels;

namespace GhostGal.Core.Translation;

/// <summary>
/// Single-slot latest-wins async translation coordinator (BoundedCapacity=1, DropOldest).
/// Cancels any stale in-flight request immediately on new dialogue arrival or Boss Key hide.
/// </summary>
public sealed class TranslationCoordinator : IDisposable
{
    private readonly Channel<TranslationRequest> _channel;
    private readonly LruTranslationCache _cache;
    private readonly object _ctsLock = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;

    private ITranslationBackend _backend;
    private CancellationTokenSource? _inFlightCts;
    private long _latestSequenceId;
    private bool _disposed;

    public event Action<TranslationOutcome>? Completed;

    public TranslationCoordinator(ITranslationBackend backend, int cacheCapacity = 512)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _cache = new LruTranslationCache(cacheCapacity);
        _channel = Channel.CreateBounded<TranslationRequest>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _workerTask = Task.Run(WorkerLoopAsync);
    }

    public void UpdateBackend(ITranslationBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        Volatile.Write(ref _backend, backend);
    }

    public void ClearCache() => _cache.Clear();

    public void Enqueue(TranslationRequest request)
    {
        if (_disposed) return;

        Interlocked.Exchange(ref _latestSequenceId, request.SequenceId);
        CancelInFlightInternal();
        _channel.Writer.TryWrite(request);
    }

    public void CancelInFlight()
    {
        Interlocked.Increment(ref _latestSequenceId);
        CancelInFlightInternal();
        while (_channel.Reader.TryRead(out _)) { }
    }

    private void CancelInFlightInternal()
    {
        lock (_ctsLock)
        {
            try { _inFlightCts?.Cancel(); } catch { }
        }
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out var request))
                {
                    await ProcessSingleAsync(request).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessSingleAsync(TranslationRequest request)
    {
        if (Volatile.Read(ref _latestSequenceId) != request.SequenceId)
        {
            return;
        }

        var cfg = request.Config.Normalize();
        string cacheKey = TranslationCacheKey.Compute(
            cfg.Provider.ToString(),
            cfg.ModelId,
            cfg.PromptVersion,
            cfg.SourceLang,
            cfg.TargetLang,
            request.SourceText,
            request.RecentContext,
            cfg.UseContext);

        if (_cache.TryGet(cacheKey, out string cached))
        {
            if (Volatile.Read(ref _latestSequenceId) == request.SequenceId)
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
            _inFlightCts = linkedCts;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var backend = Volatile.Read(ref _backend);
            string translated = await backend.TranslateAsync(request, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (!string.IsNullOrWhiteSpace(translated))
            {
                _cache.Put(cacheKey, translated);
            }

            if (Volatile.Read(ref _latestSequenceId) == request.SequenceId && !linkedCts.IsCancellationRequested)
            {
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, translated, Succeeded: true, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: null));
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on rapid page flip or Boss Key cancel; never emit stale outcome.
        }
        catch (Exception ex)
        {
            sw.Stop();
            if (Volatile.Read(ref _latestSequenceId) == request.SequenceId)
            {
                Completed?.Invoke(new TranslationOutcome(
                    request.SequenceId, request.SourceText, null, Succeeded: false, FromCache: false, ElapsedMs: sw.ElapsedMilliseconds, ErrorMessage: ex.Message));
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        CancelInFlightInternal();
        try { _shutdownCts.Cancel(); } catch { }
        try { _workerTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _shutdownCts.Dispose();
    }
}
