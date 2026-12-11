using System;
using System.Linq;
using System.Threading;
using System.Windows;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        L10n.Load();
        ThemeService.ApplyTheme(L10n.Settings.Theme);
        var customProfiles = ProfileStore.LoadCustomProfiles();
        var allProfiles = customProfiles.Concat(ProfileStore.GetUniversalPresets()).ToList();

        // Optional headless CLI mode (bypasses single-instance lock so shortcuts & Stream Deck always work):
        // DisplayDeck.exe --mode extend | primary | clone | <profile-id-or-name>
        // DisplayDeck.exe --apply "<profile name or id>"
        if (e.Args.Length >= 2)
        {
            string flag = e.Args[0].ToLowerInvariant();
            string arg = e.Args[1];
            try
            {
                if (flag == "--mode")
                {
                    string key = arg.ToLowerInvariant();
                    if (key is "extend" or "primary" or "clone")
                    {
                        var msg = DisplayEngine.ApplySystemPreset(key);
                        ProfileStore.Log($"[CLI --mode {key}] {msg}");
                        Shutdown(0);
                        return;
                    }
                    var match = allProfiles.FirstOrDefault(x =>
                        x.Id.Equals(arg, StringComparison.OrdinalIgnoreCase) ||
                        x.Name.Equals(arg, StringComparison.OrdinalIgnoreCase));
                    if (match == null) throw new Exception($"Profile not found: {arg}");
                    var res = DisplayEngine.ApplyProfile(match);
                    if (match.IncludeBrightnessAndColor)
                    {
                        Thread.Sleep(550);
                        MonitorControlService.ApplySavedBrightnessAndColor(match.Paths);
                    }
                    ProfileStore.Log($"[CLI --mode {arg}] {match.Name}: {res}");
                    Shutdown(0);
                    return;
                }
                if (flag == "--apply")
                {
                    var match = allProfiles.FirstOrDefault(x =>
                        x.Id.Equals(arg, StringComparison.OrdinalIgnoreCase) ||
                        x.Name.Equals(arg, StringComparison.OrdinalIgnoreCase));
                    if (match == null) throw new Exception($"Profile not found: {arg}");
                    var res = DisplayEngine.ApplyProfile(match);
                    if (match.IncludeBrightnessAndColor)
                    {
                        Thread.Sleep(550);
                        MonitorControlService.ApplySavedBrightnessAndColor(match.Paths);
                    }
                    ProfileStore.Log($"[CLI --apply {arg}] {match.Name}: {res}");
                    Shutdown(0);
                    return;
                }
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"[CLI ERROR] {ex.Message}");
                AppDialog.Alert(null, L10n.T("dlg.errorTitle"), $"Failed to switch display profile:\n{ex.Message}", AppDialogKind.Error);
                Shutdown(1);
                return;
            }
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
        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
