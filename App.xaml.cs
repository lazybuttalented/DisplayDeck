using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using DisplayDeck.Models;
using System.Windows;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class App : Application
{
    internal static string AppVersion { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(App).Assembly.GetName().Version!.ToString(3);

    private SingleInstanceService? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is ["--version"])
        {
            Console.WriteLine($"DisplayDeck v{AppVersion} (.NET {Environment.Version})");
            Shutdown(0);
            return;
        }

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
            AppDialog.Alert(null, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
            Shutdown(1);
            return;
        }
        if (e.Args.Length >= 2 && ProfileCommand.IsCommand(e.Args[0]))
        {
            try
            {
                var result = ProfileCommand.Apply(e.Args[0], e.Args[1], customProfiles);
                ProfileStore.Log($"[CLI {e.Args[0]} {e.Args[1]}] {result}");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"[CLI ERROR] {ex.Message}");
                AppDialog.Alert(null, L10n.T("dlg.errorTitle"), $"Failed to switch display profile:\n{ex.Message}", AppDialogKind.Error);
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
