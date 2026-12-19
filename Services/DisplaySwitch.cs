using System;
using System.Threading;
using System.Threading.Tasks;

namespace DisplayDeck.Services;

// Created and released on the caller's dispatcher (or synchronous CLI thread).
internal sealed class DisplayLease : IDisposable
{
    private static int held;
    private readonly Mutex mutex = new(false, @"Local\DisplayDeck.Topology");
    public DisplayLease()
    {
        bool local = Interlocked.CompareExchange(ref held, 1, 0) == 0;
        try
        {
            if (local && mutex.WaitOne(0)) return;
        }
        catch (AbandonedMutexException) { return; }
        catch { ReleaseLocal(local); throw; }
        ReleaseLocal(local);
        throw new InvalidOperationException(L10n.IsEnglish ? "Another display change is in progress." : "正在进行其他显示切换。");
    }

    private void ReleaseLocal(bool local)
    {
        mutex.Dispose();
        if (local) Interlocked.Exchange(ref held, 0);
    }

    public void Dispose()
    {
        mutex.ReleaseMutex();
        ReleaseLocal(true);
    }
}

// The timer does not depend on WPF message dispatch. The first decision wins.
internal sealed class DisplaySwitch(Action restore, TimeProvider clock) : IDisposable
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly object gate = new();
    private ITimer? timer;
    private long started;
    private Task? rollback;
    private bool committed, kept, cancelled;

    internal void Commit()
    {
        lock (gate)
        {
            committed = true;
            started = clock.GetTimestamp();
            if (cancelled) { Revert(); return; }
            timer = clock.CreateTimer(_ => Revert(), null, Timeout, System.Threading.Timeout.InfiniteTimeSpan);
        }
    }

    internal double Remaining => (Timeout - clock.GetElapsedTime(started)).TotalSeconds;
    internal bool Cancelled { get { lock (gate) return cancelled; } }
    internal bool Keep()
    {
        lock (gate)
        {
            if (kept) return true;
            if (!committed || cancelled || Remaining <= 0) return false;
            timer?.Dispose();
            return kept = true;
        }
    }

    internal Task Revert()
    {
        lock (gate)
        {
            if (kept) return Task.CompletedTask;
            cancelled = true;
            timer?.Dispose();
            if (!committed) return Task.CompletedTask;
            return rollback ??= Task.Run(restore);
        }
    }

    public void Dispose() { lock (gate) timer?.Dispose(); }
}
