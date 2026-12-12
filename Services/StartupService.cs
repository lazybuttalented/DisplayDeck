using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DisplayDeck.Services;

/// <summary>
/// Manages per-user Windows Startup registration under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DisplayDeck";

    private static string GetExecutablePath()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            exe = Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exe))
            exe = Path.Combine(AppContext.BaseDirectory, "DisplayDeck.exe");
        return exe;
    }

    private static bool IsCurrentApp(string? value)
    {
        var command = value?.Trim();
        return string.Equals(command, $"\"{GetExecutablePath()}\" --minimized", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return IsCurrentApp(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enable)
            {
                string exe = GetExecutablePath();
                key.SetValue(ValueName, $"\"{exe}\" --minimized", RegistryValueKind.String);
            }
            else
            {
                if (IsCurrentApp(key.GetValue(ValueName) as string))
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[StartupService] Failed to update startup entry: {ex.Message}");
            return false;
        }
    }
}
