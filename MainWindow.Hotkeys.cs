using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow
{
    private readonly Dictionary<int, string> _hotkeyIdToProfileId = new();

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isRecordingHotkey) return;

        Key realKey = e.Key == Key.System ? e.SystemKey : e.Key;
        uint pressedVk = (uint)KeyInterop.VirtualKeyFromKey(realKey);
        if (pressedVk == 0) return;
        uint pressedMods = GetCurrentWin32Modifiers();

        // Check Next-Monitor shortcut
        if (L10n.Settings.NextMonitorHotkeyVk != 0 &&
            pressedVk == L10n.Settings.NextMonitorHotkeyVk &&
            pressedMods == L10n.Settings.NextMonitorHotkeyMods)
        {
            MoveToNextMonitorAction();
            e.Handled = true;
            return;
        }

        // Check Per-Profile shortcuts
        var match = _customProfiles.FirstOrDefault(p => p.HotkeyVk != 0 && p.HotkeyVk == pressedVk && p.HotkeyMods == pressedMods);
        if (match != null)
        {
            ApplyProfile(match);
            e.Handled = true;
        }
    }

    private static uint GetCurrentWin32Modifiers()
    {
        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= 0x0001;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= 0x0002;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= 0x0004;
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= 0x0008;
        return mods;
    }

    private void UnregisterAllGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        WindowPlacementService.UnregisterHotKey(hwnd, WindowPlacementService.HOTKEY_ID_NEXT_MONITOR);
        foreach (int id in _hotkeyIdToProfileId.Keys)
        {
            WindowPlacementService.UnregisterHotKey(hwnd, id);
        }
        _hotkeyIdToProfileId.Clear();
    }

    private void RegisterAllGlobalHotkeys(bool showConflictToast)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        UnregisterAllGlobalHotkeys();

        // 1. Next-Monitor window mover hotkey
        uint nextVk = L10n.Settings.NextMonitorHotkeyVk;
        uint nextMods = L10n.Settings.NextMonitorHotkeyMods;
        if (nextVk != 0)
        {
            bool ok = WindowPlacementService.RegisterHotKey(hwnd, WindowPlacementService.HOTKEY_ID_NEXT_MONITOR, nextMods | WindowPlacementService.MOD_NOREPEAT, nextVk);
            if (!ok && showConflictToast)
                ShowToast(L10n.F("toast.hotkeyConflict", WindowPlacementService.FormatHotkey(nextMods, nextVk)));
        }

        // 2. Per-Profile global hotkeys (works even when DisplayDeck is minimized to system tray)
        int nextId = WindowPlacementService.HOTKEY_ID_PROFILE_BASE;
        foreach (var prof in _customProfiles)
        {
            if (prof.HotkeyVk == 0) continue;
            int hkId = nextId++;
            bool ok = WindowPlacementService.RegisterHotKey(hwnd, hkId, prof.HotkeyMods | WindowPlacementService.MOD_NOREPEAT, prof.HotkeyVk);
            if (ok)
            {
                _hotkeyIdToProfileId[hkId] = prof.Id;
            }
            else if (showConflictToast)
            {
                ShowToast(L10n.F("toast.profileHotkeyConflict", prof.Name, WindowPlacementService.FormatHotkey(prof.HotkeyMods, prof.HotkeyVk)));
            }
        }
    }

    /// <summary>
    /// Returns the conflicting feature/profile display name if (mods, vk) is already bound inside DisplayDeck, otherwise null.
    /// </summary>
    private string? FindInternalHotkeyConflict(uint mods, uint vk, string? excludeProfileId = null, bool includeNextMonitor = true)
    {
        if (vk == 0) return null;
        if (includeNextMonitor && L10n.Settings.NextMonitorHotkeyVk == vk && L10n.Settings.NextMonitorHotkeyMods == mods)
            return L10n.T("set.hk.nextLabel");

        var dup = _customProfiles.FirstOrDefault(p =>
            p.HotkeyVk == vk &&
            p.HotkeyMods == mods &&
            !string.Equals(p.Id, excludeProfileId, StringComparison.OrdinalIgnoreCase));
        return dup?.Name;
    }

    private bool HandleWmHotkey(int id)
    {
        if (id == WindowPlacementService.HOTKEY_ID_NEXT_MONITOR)
        {
            MoveToNextMonitorAction();
            return true;
        }

        if (_hotkeyIdToProfileId.TryGetValue(id, out string? profId))
        {
            var prof = _customProfiles.FirstOrDefault(p => p.Id == profId);
            if (prof != null)
            {
                ApplyProfile(prof);
                return true;
            }
        }

        return false;
    }

    private void MoveToNextMonitorAction()
    {
        var mons = WindowPlacementService.GetActiveMonitors();
        int idx = WindowPlacementService.MoveWindowToNextMonitor(this);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (mons.Count <= 1) ShowToast(L10n.T("toast.singleMonitor"));
        else ShowToast(L10n.F("toast.movedMonitor", idx));
    }
}
