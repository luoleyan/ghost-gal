using GhostGal.SpikeCapture;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class CallbackPauseBarrierTests
{
    [Fact]
    public void LateExitAfterDisposeTimeout_DoesNotThrowObjectDisposedException()
    {
        var barrier = new CallbackPauseBarrier();
        Assert.True(barrier.TryEnter());

        // Pause & Dispose time out while callback is still in flight.
        Assert.False(barrier.PauseAndWait(TimeSpan.FromMilliseconds(30)));
        Assert.False(barrier.DisposeAndWait(TimeSpan.FromMilliseconds(30)));

        // Late callback completion MUST NOT throw ObjectDisposedException!
        var ex = Record.Exception(() => barrier.Exit());
        Assert.Null(ex);
        Assert.Equal(0, barrier.ActiveCount);
    }

    [Fact]
    public async Task ConcurrentEnterExitAndPause_NeverSignalsIdleWhileCallbackIsActive()
    {
        using var barrier = new CallbackPauseBarrier();
        using var cts = new CancellationTokenSource();
        int runningCallbacks = 0;
        int overlapDetected = 0;

        using var allStarted = new CountdownEvent(8);
        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            allStarted.Signal();
            while (!cts.IsCancellationRequested)
            {
                if (barrier.TryEnter())
                {
                    try
                    {
                        Interlocked.Increment(ref runningCallbacks);
                        Thread.SpinWait(50);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref runningCallbacks);
                        barrier.Exit();
                    }
                }
            }
        })).ToArray();

        Assert.True(allStarted.Wait(TimeSpan.FromSeconds(5)));

        try
        {
            for (int i = 0; i < 4000; i++)
            {
                bool drained = barrier.PauseAndWait(TimeSpan.FromSeconds(2));
                Assert.True(drained);
                if (Volatile.Read(ref runningCallbacks) != 0 || barrier.ActiveCount != 0)
                {
                    Interlocked.Increment(ref overlapDetected);
                }
                barrier.Resume();
                Thread.SpinWait(100);
            }
        }
        finally
        {
            cts.Cancel();
            await Task.WhenAll(workers);
        }

        Assert.Equal(0, overlapDetected);
    }
}
