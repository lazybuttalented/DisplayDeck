using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DisplayDeck.Services;

/// <summary>
/// Ensures only one GUI instance of DisplayDeck runs per user session.
/// Launching a second GUI instance wakes and focuses the existing window via a named pipe.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = "Local\\DisplayDeck_SingleInstance_v1";

    // Named pipes are machine-global (unlike "Local\\" mutexes), so scope the pipe name to the
    // current user + logon session to avoid collisions under Fast User Switching / RDP.
    private static readonly string PipeName = BuildPipeName();

    private static string BuildPipeName()
    {
        string user;
        try { user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName; }
        catch { user = Environment.UserName; }
        return $"DisplayDeck_Activate_Pipe_v2_{user}_{Process.GetCurrentProcess().SessionId}";
    }

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private bool _ownsMutex;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _exitRegistration;

    internal void ListenForUninstall(Action exit)
    {
        // PID-specific: other installations and portable copies must not be shut down.
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset,
            $@"Local\DisplayDeck.Uninstall.{Environment.ProcessId}");
        _exitRegistration = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => exit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public bool TryAcquire(Action onActivateRequested)
    {
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            NotifyExistingInstance();
            return false;
        }

        _cts = new CancellationTokenSource();
        _ = ListenLoopAsync(onActivateRequested, _cts.Token);
        return true;
    }

    private static void NotifyExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(800);
            byte[] payload = Encoding.UTF8.GetBytes("ACTIVATE");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch { }
    }

    private static async Task ListenLoopAsync(Action onActivateRequested, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                byte[] command = new byte[8];
                await server.ReadExactlyAsync(command, timeout.Token).ConfigureAwait(false);
                if (command.AsSpan().SequenceEqual("ACTIVATE"u8))
                    onActivateRequested();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (EndOfStreamException) { }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Back off on failures instead of spinning tightly.
                try { await Task.Delay(1000, ct).ConfigureAwait(false); }
                catch { break; }
            }
        }
    }

    public void Dispose()
    {
        _exitRegistration?.Unregister(null);
        _exitEvent?.Dispose();
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;

        if (_mutex != null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
            try { _mutex.Dispose(); } catch { }
            _mutex = null;
            _ownsMutex = false;
        }
    }
}
