using GhostGal.Core.Threading;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class CallbackPauseBarrierTests
{
    [Fact]
    public void LateExitAfterDisposeTimeout_DoesNotThrowObjectDisposedException()
    {
        var barrier = new CallbackPauseBarrier();
        Assert.True(barrier.TryEnter());
        Assert.False(barrier.PauseAndWait(TimeSpan.FromMilliseconds(25)));
        Assert.False(barrier.DisposeAndWait(TimeSpan.FromMilliseconds(25)));

        var ex = Record.Exception(() => barrier.Exit());
        Assert.Null(ex);
        Assert.Equal(0, barrier.ActiveCount);
    }

    [Fact]
    public async Task ConcurrentEnterExitAndPause_NeverSignalsIdleWhileCallbackIsActive()
    {
        using var barrier = new CallbackPauseBarrier();
        using var cts = new CancellationTokenSource();
        int running = 0;
        int overlaps = 0;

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
                        Interlocked.Increment(ref running);
                        Thread.SpinWait(50);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref running);
                        barrier.Exit();
                    }
                }
            }
        })).ToArray();

        Assert.True(allStarted.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            for (int i = 0; i < 3000; i++)
            {
                Assert.True(barrier.PauseAndWait(TimeSpan.FromSeconds(2)));
                if (Volatile.Read(ref running) != 0 || barrier.ActiveCount != 0)
                {
                    Interlocked.Increment(ref overlaps);
                }
                barrier.Resume();
                Thread.SpinWait(80);
            }
        }
        finally
        {
            cts.Cancel();
            await Task.WhenAll(workers);
        }

        Assert.Equal(0, overlaps);
    }
}
