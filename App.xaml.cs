using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DisplayDeck.Models;
using System.Windows;
using System.Windows.Threading;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class App : Application
{
    private const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint dwProcessId);

    internal static string AppVersion { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(App).Assembly.GetName().Version!.ToString(3);

    private SingleInstanceService? _singleInstance;
    private static bool _globalHandlersRegistered;

    private static void WriteCliLine(TextWriter writer, string message)
    {
        try
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            writer.WriteLine(message);
            writer.Flush();
        }
        catch { }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        if (_globalHandlersRegistered) return;
        _globalHandlersRegistered = true;

        DispatcherUnhandledException += (_, args) =>
        {
            ProfileStore.Log($"[UNHANDLED UI] {args.Exception}");
            args.Handled = true;
            try
            {
                AppDialog.Alert(MainWindow is { IsVisible: true } ? MainWindow : null,
                    L10n.T("dlg.errorTitle"),
                    args.Exception.Message,
                    AppDialogKind.Error);
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            ProfileStore.Log($"[UNHANDLED DOMAIN] (terminating={args.IsTerminating}) {args.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ProfileStore.Log($"[UNOBSERVED TASK] {args.Exception}");
            args.SetObserved();
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        if (e.Args is ["--version"])
        {
            WriteCliLine(Console.Out, $"DisplayDeck v{AppVersion} (.NET {Environment.Version})");
            Shutdown(0);
            return;
        }

        // Dedicated elevated helper verb to install an external .icm/.icc file into Windows Color folder without PowerShell
        if (e.Args is ["--install-icc", var iccSource])
        {
            try
            {
                MonitorControlService.InstallColorProfileFile(iccSource);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"[INSTALL-ICC ERROR] {ex.Message}");
                Shutdown(1);
            }
            return;
        }

        bool isCliProfileCmd = e.Args.Length >= 2 && ProfileCommand.IsCommand(e.Args[0]);

        List<DisplayProfile> customProfiles;
        try
        {
            L10n.Load();
            ThemeService.ApplyTheme(L10n.Settings.Theme);
            Directory.CreateDirectory(ProfileStore.DataDir);
            customProfiles = ProfileStore.LoadCustomProfiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ProfileStore.Log($"[STARTUP ERROR] {ex.Message}");
            if (isCliProfileCmd)
                WriteCliLine(Console.Error, $"DisplayDeck error: {ex.Message}");
            else
                AppDialog.Alert(null, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
            Shutdown(1);
            return;
        }

        if (isCliProfileCmd)
        {
            try
            {
                var result = ProfileCommand.Apply(e.Args[0], e.Args[1], customProfiles);
                ProfileStore.Log($"[CLI {e.Args[0]} {e.Args[1]}] {result}");
                WriteCliLine(Console.Out, result);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"[CLI ERROR] {ex.Message}");
                WriteCliLine(Console.Error, $"DisplayDeck error: {ex.Message}");
                Shutdown(1);
            }
            return;
        }

        // Single-instance check for GUI mode: wake existing window if already running
        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquire(() => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MainWindow is MainWindow mw)
                mw.BringToForegroundFromTrayOrBackground();
        }))))
        {
            Shutdown(0);
            return;
        }

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        var win = new MainWindow(customProfiles, startMinimized);
        MainWindow = win;
        _singleInstance.ListenForUninstall(() => Dispatcher.BeginInvoke(new Action(win.ExitForUninstall)));
        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
