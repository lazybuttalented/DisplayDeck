using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows;
using DisplayDeck.Models;
using WinForms = System.Windows.Forms;

namespace DisplayDeck.Services;

/// <summary>
/// Manages the Windows System Tray (NotifyIcon) residency and modern WPF rounded popup menu.
/// Properly disposes the owned tray Icon handle and closes any open popup menu on shutdown.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon? _ownedIcon;
    private readonly Action _onShowWindow;
    private readonly Action<DisplayProfile> _onApplyProfile;
    private readonly Action _onExitRequested;

    private List<DisplayProfile> _customProfiles = new();
    private List<DisplayProfile> _systemPresets = new();
    private string? _activeProfileId;
    private TrayMenuWindow? _activeMenu;
    private bool _disposed;

    public TrayService(
        Action onShowWindow,
        Action<DisplayProfile> onApplyProfile,
        Action onExitRequested)
    {
        _onShowWindow = onShowWindow;
        _onApplyProfile = onApplyProfile;
        _onExitRequested = onExitRequested;

        _ownedIcon = LoadTrayIcon();
        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _ownedIcon ?? SystemIcons.Application,
            Text = "DisplayDeck",
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => _onShowWindow();
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                CloseActiveMenu();
                _onShowWindow();
            }
            else if (e.Button == WinForms.MouseButtons.Right)
            {
                WindowPlacementService.GetCursorPos(out var cursorPt);
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => ShowCustomContextMenu(cursorPt)));
            }
        };
    }

    private static Icon? LoadTrayIcon()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/displaydeck.ico"));
            if (streamInfo != null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s);
            }
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                return Icon.ExtractAssociatedIcon(exe);
        }
        catch { }

        return null;
    }

    public void RefreshMenu(List<DisplayProfile> customProfiles, List<DisplayProfile> systemPresets, string? activeProfileId)
    {
        if (_disposed) return;
        _customProfiles = new List<DisplayProfile>(customProfiles);
        _systemPresets = new List<DisplayProfile>(systemPresets);
        _activeProfileId = activeProfileId;
    }

    private void ShowCustomContextMenu(WindowPlacementService.POINT cursorPt)
    {
        if (_disposed) return;

        CloseActiveMenu();

        var menu = new TrayMenuWindow(
            _customProfiles,
            _systemPresets,
            _activeProfileId,
            cursorPt,
            _onShowWindow,
            _onApplyProfile,
            _onExitRequested);

        _activeMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeMenu, menu))
                _activeMenu = null;
        };
        menu.Show();
    }

    private void CloseActiveMenu()
    {
        if (_activeMenu == null) return;
        var menu = _activeMenu;
        _activeMenu = null;
        try { menu.DismissImmediate(); } catch { }
    }

    public void ShowMinimizedHint()
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(2400, "DisplayDeck", L10n.T("tray.minimizedTip"), WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            CloseActiveMenu();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _ownedIcon?.Dispose();
        }
        catch { }
    }
}
