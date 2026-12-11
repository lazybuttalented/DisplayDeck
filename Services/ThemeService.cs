using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DisplayDeck.Services;

public static class ThemeService
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsDarkActive { get; private set; }

    public static bool ResolveIsDark(string themeSetting)
    {
        if (string.Equals(themeSetting, "dark", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(themeSetting, "light", StringComparison.OrdinalIgnoreCase)) return false;

        // "system": check Windows AppsUseLightTheme registry key
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
                return v == 0;
        }
        catch { }
        return false;
    }

    public static void ApplyTheme(string themeSetting, Window? targetWindow = null)
    {
        IsDarkActive = ResolveIsDark(themeSetting);
        var res = Application.Current.Resources;

        if (IsDarkActive)
        {
            SetBrush(res, "BrandBrush", "#5F64FD");
            SetBrush(res, "BrandHoverBrush", "#7579FF");
            SetBrush(res, "BrandSoftBrush", "#242848");
            SetBrush(res, "CanvasBrush", "#111318");
            SetBrush(res, "SurfaceBrush", "#1A1D24");
            SetBrush(res, "SurfaceAltBrush", "#161920");
            SetBrush(res, "ElevatedBrush", "#222632");
            SetBrush(res, "DividerBrush", "#262B38");
            SetBrush(res, "BorderSubtleBrush", "#2E3444");
            SetBrush(res, "CardPreviewBrush", "#232836");
            SetBrush(res, "InputBgBrush", "#232734");
            SetBrush(res, "HoverFillBrush", "#282E3D");
            SetBrush(res, "TextPrimaryBrush", "#F3F4F6");
            SetBrush(res, "TextSecondaryBrush", "#9CA3AF");
            SetBrush(res, "TextMutedBrush", "#6B7280");
            SetBrush(res, "TileBgBrush", "#2D3346");
            SetBrush(res, "TileBorderBrush", "#475569");
            SetBrush(res, "PillOverlayBgBrush", "#E61E222D");
            SetBrush(res, "ScrollTrackBrush", "#1D202A");
            SetBrush(res, "ScrollThumbBrush", "#6B7280");
            SetBrush(res, "ScrollThumbHoverBrush", "#9CA3AF");
            SetBrush(res, "ScrollArrowBrush", "#8B93A3");
            SetBrush(res, "ThemePillActiveBrush", "#2D3347");
            SetBrush(res, "ToggleOffTrackBrush", "#3A4154");
        }
        else
        {
            SetBrush(res, "BrandBrush", "#434AF9");
            SetBrush(res, "BrandHoverBrush", "#5F64FD");
            SetBrush(res, "BrandSoftBrush", "#EEF0FF");
            SetBrush(res, "CanvasBrush", "#F4F4F6");
            SetBrush(res, "SurfaceBrush", "#FFFFFF");
            SetBrush(res, "SurfaceAltBrush", "#FAFAFC");
            SetBrush(res, "ElevatedBrush", "#F8F9FB");
            SetBrush(res, "DividerBrush", "#F2F2F4");
            SetBrush(res, "BorderSubtleBrush", "#E5E7EB");
            SetBrush(res, "CardPreviewBrush", "#EBEEF5");
            SetBrush(res, "InputBgBrush", "#F4F4F6");
            SetBrush(res, "HoverFillBrush", "#F2F2F4");
            SetBrush(res, "TextPrimaryBrush", "#252525");
            SetBrush(res, "TextSecondaryBrush", "#696F7A");
            SetBrush(res, "TextMutedBrush", "#9097A5");
            SetBrush(res, "TileBgBrush", "#FFFFFF");
            SetBrush(res, "TileBorderBrush", "#CBD5E1");
            SetBrush(res, "PillOverlayBgBrush", "#EBFFFFFF");
            SetBrush(res, "ScrollTrackBrush", "#F2F3F7");
            SetBrush(res, "ScrollThumbBrush", "#BFC6D4");
            SetBrush(res, "ScrollThumbHoverBrush", "#8F99AC");
            SetBrush(res, "ScrollArrowBrush", "#949EB0");
            SetBrush(res, "ThemePillActiveBrush", "#EEEEEC");
            SetBrush(res, "ToggleOffTrackBrush", "#C9CDC9");
        }

        if (targetWindow != null)
            ApplyWindowDwmTheme(targetWindow, IsDarkActive);
    }

    public static void ApplyWindowDwmTheme(Window win, bool isDark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref val, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch { }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        res[key] = brush;
    }

    public static SolidColorBrush FrozenBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Color GetCanvasColor() =>
        IsDarkActive ? Color.FromRgb(0x11, 0x13, 0x18) : Color.FromRgb(0xF4, 0xF4, 0xF6);
}
