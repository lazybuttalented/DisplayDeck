using System;
using System.Threading;
using System.Threading.Tasks;

namespace DisplayDeck.Services;

// Serialize DDC calls per monitor. A newer request supersedes queued work and pending reads.
internal sealed class BrightnessQueue
{
    private readonly SemaphoreSlim device = new(1, 1);
    private long version;
    internal bool Busy { get; private set; }

    internal async Task SendAsync(Func<Task<bool>> write, Action<bool> sent,
        Func<Task<int?>>? read, Action<int> measured, Func<bool> valid, Func<Task>? delay = null)
    {
        long request = Interlocked.Increment(ref version);
        bool Current() => request == Interlocked.Read(ref version) && valid();
        Busy = true;
        try
        {
            await device.WaitAsync();
            try
            {
                if (!Current()) return;
                bool ok = await write();
                if (Current() || (ok && valid())) sent(ok);
                if (!ok || !Current() || read == null) return;
            }
            finally { device.Release(); }

            await (delay?.Invoke() ?? Task.Delay(500));
            if (!Current()) return;
            await device.WaitAsync();
            try
            {
                if (!Current()) return;
                var value = await read();
                if (Current() && value.HasValue) measured(value.Value);
            }
            finally { device.Release(); }
        }
        finally { if (request == Interlocked.Read(ref version)) Busy = false; }
    }
}
