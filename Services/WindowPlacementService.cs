using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DisplayDeck.Services;

public class ActiveMonitorBounds
{
    public int Index { get; set; }
    public string GdiName { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public string UidKey { get; set; } = "";
    public bool IsPrimary { get; set; }
    public int WorkLeft { get; set; }
    public int WorkTop { get; set; }
    public int WorkRight { get; set; }
    public int WorkBottom { get; set; }
    public int WorkWidth => WorkRight - WorkLeft;
    public int WorkHeight => WorkBottom - WorkTop;
}

public static class WindowPlacementService
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_GETMINMAXINFO = 0x0024;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int HOTKEY_ID_NEXT_MONITOR = 9101;
    public const int HOTKEY_ID_PROFILE_BASE = 9200;
    public const uint MOD_NOREPEAT = 0x4000;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static Thickness GetMaximizedBorderPadding(Window win)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(win);
        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd != IntPtr.Zero)
        {
            IntPtr mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero && GetWindowRect(hwnd, out var wr))
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(mon, ref mi))
                {
                    double left = Math.Max(0, (mi.rcWork.Left - wr.Left) / dpi.DpiScaleX);
                    double top = Math.Max(0, (mi.rcWork.Top - wr.Top) / dpi.DpiScaleY);
                    double right = Math.Max(0, (wr.Right - mi.rcWork.Right) / dpi.DpiScaleX);
                    double bottom = Math.Max(0, (wr.Bottom - mi.rcWork.Bottom) / dpi.DpiScaleY);
                    if (left > 0.5 || top > 0.5 || right > 0.5 || bottom > 0.5)
                        return new Thickness(left, top, right, bottom);
                }
            }
        }

        // Standard Windows 10/11 frame bleed fallback (SM_CXSIZEFRAME/CYSIZEFRAME + SM_CXPADDEDBORDER)
        int pad = GetSystemMetrics(92);
        double fx = (GetSystemMetrics(32) + pad) / dpi.DpiScaleX;
        double fy = (GetSystemMetrics(33) + pad) / dpi.DpiScaleY;
        return new Thickness(Math.Max(0, fx), Math.Max(0, fy), Math.Max(0, fx), Math.Max(0, fy));
    }

    public static void HandleWmGetMinMaxInfo(Window win, IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(monitor, ref mi))
            {
                mmi.ptMaxPosition.X = Math.Abs(mi.rcWork.Left - mi.rcMonitor.Left);
                mmi.ptMaxPosition.Y = Math.Abs(mi.rcWork.Top - mi.rcMonitor.Top);
                mmi.ptMaxSize.X = Math.Abs(mi.rcWork.Right - mi.rcWork.Left);
                mmi.ptMaxSize.Y = Math.Abs(mi.rcWork.Bottom - mi.rcWork.Top);
            }
        }

        // Enforce WPF MinWidth / MinHeight at the current monitor DPI (clamped to current monitor work area for small screens)
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(win);
        if (win.MinWidth > 0)
        {
            int minW = (int)Math.Ceiling(win.MinWidth * dpi.DpiScaleX);
            if (mmi.ptMaxSize.X > 0) minW = Math.Min(minW, mmi.ptMaxSize.X);
            mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, minW);
        }
        if (win.MinHeight > 0)
        {
            int minH = (int)Math.Ceiling(win.MinHeight * dpi.DpiScaleY);
            if (mmi.ptMaxSize.Y > 0) minH = Math.Min(minH, mmi.ptMaxSize.Y);
            mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, minH);
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    public static bool GetMonitorWorkAreaForPoint(POINT pt, out RECT rcWork, out double dpiScaleX, out double dpiScaleY)
    {
        rcWork = default;
        dpiScaleX = 1.0;
        dpiScaleY = 1.0;

        IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;

        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;

        rcWork = mi.rcWork;
        try
        {
            if (GetDpiForMonitor(hMon, 0, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
            {
                dpiScaleX = dx / 96.0;
                dpiScaleY = dy / 96.0;
            }
        }
        catch { }

        return true;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    public static void TrimWorkingSetForTray()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    public static List<ActiveMonitorBounds> GetActiveMonitors(List<Models.SavedPath>? preCapturedCcdPaths = null)
    {
        var list = new List<ActiveMonitorBounds>();
        List<Models.SavedPath> ccdPaths = preCapturedCcdPaths ?? new();
        if (preCapturedCcdPaths == null)
        {
            try { ccdPaths = DisplayEngine.CaptureCurrentLayout(); } catch { }
        }

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                // Match friendly name & UID by matching coordinates with CCD layout
                var matched = ccdPaths.FirstOrDefault(p =>
                    p.SrcPosX == mi.rcMonitor.Left && p.SrcPosY == mi.rcMonitor.Top);

                string friendly = matched != null && !string.IsNullOrWhiteSpace(matched.MonitorName)
                    ? matched.MonitorName
                    : mi.szDevice.Replace(@"\\.\", "");
                string uid = matched != null
                    ? DisplayEngine.ExtractUidToken(matched.MonitorDevicePath)
                    : mi.szDevice;

                // If cloned, combine names neatly (e.g. Display A | Display B)
                if (matched != null)
                {
                    var groupNames = ccdPaths
                        .Where(p => p.SrcPosX == matched.SrcPosX && p.SrcPosY == matched.SrcPosY)
                        .Select(p => p.MonitorName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Distinct()
                        .ToList();
                    if (groupNames.Count > 1) friendly = string.Join(" | ", groupNames);
                }

                list.Add(new ActiveMonitorBounds
                {
                    GdiName = mi.szDevice,
                    FriendlyName = friendly,
                    UidKey = string.IsNullOrEmpty(uid) ? mi.szDevice : uid,
                    IsPrimary = (mi.dwFlags & 1) != 0,
                    WorkLeft = mi.rcWork.Left,
                    WorkTop = mi.rcWork.Top,
                    WorkRight = mi.rcWork.Right,
                    WorkBottom = mi.rcWork.Bottom
                });
            }
            return true;
        }, IntPtr.Zero);

        // Sort consistently left-to-right, top-to-bottom
        list = list.OrderBy(m => m.WorkLeft).ThenBy(m => m.WorkTop).ToList();
        for (int i = 0; i < list.Count; i++) list[i].Index = i + 1;
        return list;
    }

    public static void CenterWindowOnMonitor(Window win, ActiveMonitorBounds mon, bool showWindow = true)
    {
        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == IntPtr.Zero) return;

        bool wasMaximized = win.WindowState == WindowState.Maximized;
        if (showWindow && wasMaximized)
            win.WindowState = WindowState.Normal;

        int curW = 0, curH = 0;
        if (wasMaximized && !showWindow)
        {
            var wpRead = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(hwnd, ref wpRead))
            {
                curW = wpRead.rcNormalPosition.Right - wpRead.rcNormalPosition.Left;
                curH = wpRead.rcNormalPosition.Bottom - wpRead.rcNormalPosition.Top;
            }
        }
        else if (GetWindowRect(hwnd, out var wr))
        {
            curW = wr.Right - wr.Left;
            curH = wr.Bottom - wr.Top;
        }
        if (curW < 300 || curH < 300)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(win);
            double wDip = win.ActualWidth > 0 ? win.ActualWidth : (win.Width > 0 ? win.Width : 980);
            double hDip = win.ActualHeight > 0 ? win.ActualHeight : (win.Height > 0 ? win.Height : 680);
            curW = Math.Max(300, (int)Math.Round(wDip * dpi.DpiScaleX));
            curH = Math.Max(300, (int)Math.Round(hDip * dpi.DpiScaleY));
        }

        int maxW = Math.Max(400, mon.WorkWidth - 36);
        int maxH = Math.Max(400, mon.WorkHeight - 36);
        int newW = Math.Min(curW, maxW);
        int newH = Math.Min(curH, maxH);

        int x = mon.WorkLeft + (mon.WorkWidth - newW) / 2;
        int y = mon.WorkTop + (mon.WorkHeight - newH) / 2;

        if (!showWindow && wasMaximized)
        {
            // Silently clear maximized state & move hidden HWND without triggering SW_RESTORE visibility flash
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(hwnd, ref wp))
            {
                wp.showCmd = 0; // SW_HIDE
                wp.rcNormalPosition = new RECT { Left = x, Top = y, Right = x + newW, Bottom = y + newH };
                SetWindowPlacement(hwnd, ref wp);
            }
        }

        uint flags = showWindow ? (SWP_NOZORDER | SWP_SHOWWINDOW) : (SWP_NOZORDER | SWP_NOACTIVATE);
        SetWindowPos(hwnd, IntPtr.Zero, x, y, newW, newH, flags);
    }

    public static ActiveMonitorBounds? ResolveLaunchTargetMonitor(AppSettings settings, List<ActiveMonitorBounds>? mons = null)
    {
        mons ??= GetActiveMonitors();
        if (mons.Count == 0) return null;

        ActiveMonitorBounds? target = null;
        if (settings.LaunchScreenMode == "cursor")
        {
            if (GetCursorPos(out var pt))
            {
                IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    target = mons.FirstOrDefault(m => m.GdiName.Equals(mi.szDevice, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
        else if (settings.LaunchScreenMode == "monitor" && !string.IsNullOrEmpty(settings.LaunchMonitorUid))
        {
            target = mons.FirstOrDefault(m =>
                m.UidKey.Equals(settings.LaunchMonitorUid, StringComparison.OrdinalIgnoreCase) ||
                m.GdiName.Equals(settings.LaunchMonitorUid, StringComparison.OrdinalIgnoreCase));
        }

        // Fallback ("system" or unavailable chosen monitor): primary display
        return target ?? mons.FirstOrDefault(m => m.IsPrimary) ?? mons[0];
    }

    public static bool IsWindowOnMonitor(Window win, ActiveMonitorBounds mon)
    {
        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == IntPtr.Zero) return false;
        IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(hMon, ref mi) &&
               mi.szDevice.Equals(mon.GdiName, StringComparison.OrdinalIgnoreCase);
    }

    public static void PositionOnStartup(Window win, AppSettings settings, bool showWindow = true)
    {
        var target = ResolveLaunchTargetMonitor(settings);
        if (target == null) return;
        CenterWindowOnMonitor(win, target, showWindow);
    }

    public static ActiveMonitorBounds? GetMonitorForWindow(Window? win)
    {
        if (win == null || !win.IsVisible) return null;
        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == IntPtr.Zero) return null;

        // Use MONITOR_DEFAULTTONULL (0) first so if the window's old display was disconnected, caller can safely fall back to active primary
        IntPtr hMon = MonitorFromWindow(hwnd, 0);
        if (hMon == IntPtr.Zero)
            hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return null;

        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi)) return null;

        var mons = GetActiveMonitors();
        return mons.FirstOrDefault(m => m.GdiName.Equals(mi.szDevice, StringComparison.OrdinalIgnoreCase));
    }

    public static int MoveWindowToNextMonitor(Window win)
    {
        var mons = GetActiveMonitors();
        if (mons.Count == 0) return 0;

        var hwnd = new WindowInteropHelper(win).Handle;
        IntPtr hCur = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        int curIdx = 0;
        if (GetMonitorInfo(hCur, ref mi))
        {
            int found = mons.FindIndex(m => m.GdiName.Equals(mi.szDevice, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) curIdx = found;
        }

        int nextIdx = mons.Count > 1 ? (curIdx + 1) % mons.Count : curIdx;
        bool wasMaximized = win.WindowState == WindowState.Maximized;

        CenterWindowOnMonitor(win, mons[nextIdx]);
        if (wasMaximized)
        {
            win.WindowState = WindowState.Maximized;
        }
        return mons[nextIdx].Index;
    }

    /// <summary>
    /// Rejects bare single character/navigation keys without modifier keys so global hotkeys cannot hijack normal typing.
    /// Function keys F1–F24 are exempt.
    /// </summary>
    internal static bool IsValidGlobalHotkey(uint mods, Key key)
    {
        if (key is Key.None or Key.Escape or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return false;

        if ((mods & 0x000F) != 0)
            return true;

        return key >= Key.F1 && key <= Key.F24;
    }

    public static string FormatHotkey(uint mods, uint vk)
    {
        if (vk == 0) return L10n.T("set.hk.none");
        var parts = new List<string>();
        if ((mods & 0x0002) != 0) parts.Add("Ctrl");
        if ((mods & 0x0001) != 0) parts.Add("Alt");
        if ((mods & 0x0004) != 0) parts.Add("Shift");
        if ((mods & 0x0008) != 0) parts.Add("Win");
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        string keyLabel = key switch
        {
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Left => "←",
            Key.Right => "→",
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            _ => key.ToString()
        };
        parts.Add(keyLabel);
        return string.Join(" + ", parts);
    }

    /// <summary>
    /// Renders a hotkey into a TextBlock using crisp vector '+' and arrow glyphs that share the exact
    /// same optical horizontal centerline (avoiding font-fallback baseline mismatch between '+' and '→').
    /// </summary>
    public static void PopulateHotkeyTextBlock(TextBlock tb, uint mods, uint vk, string? prefix = null)
    {
        tb.Inlines.Clear();
        if (!string.IsNullOrEmpty(prefix))
            tb.Inlines.Add(new Run(prefix));

        if (vk == 0)
        {
            tb.Inlines.Add(new Run(L10n.T("set.hk.none")));
            return;
        }

        double fs = tb.FontSize > 0 ? tb.FontSize : 12.5;
        double iconH = Math.Round(fs * 0.68, 1);
        double stroke = Math.Max(1.25, Math.Round(fs * 0.125, 2));
        double gap = Math.Max(3.5, Math.Round(fs * 0.36, 1));

        UIElement MakeGlyph(string pathData, double w, double h, Thickness margin)
        {
            var p = new Path
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = stroke,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = w,
                Height = h,
                Stretch = Stretch.Uniform,
                Margin = margin,
                VerticalAlignment = VerticalAlignment.Center
            };
            p.SetBinding(Shape.StrokeProperty, new Binding("Foreground") { Source = tb });
            return p;
        }

        var tokens = new List<string>();
        if ((mods & 0x0002) != 0) tokens.Add("Ctrl");
        if ((mods & 0x0001) != 0) tokens.Add("Alt");
        if ((mods & 0x0004) != 0) tokens.Add("Shift");
        if ((mods & 0x0008) != 0) tokens.Add("Win");

        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        string keyToken = key switch
        {
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Left => "←",
            Key.Right => "→",
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            _ => key.ToString()
        };
        tokens.Add(keyToken);

        for (int i = 0; i < tokens.Count; i++)
        {
            if (i > 0)
            {
                // Vector '+' centered vertically to match arrow shafts and Latin cap center
                var plus = MakeGlyph("M 1,5 H 9 M 5,1 V 9", iconH * 0.86, iconH * 0.86, new Thickness(gap, 0, gap, 0));
                tb.Inlines.Add(new InlineUIContainer(plus) { BaselineAlignment = BaselineAlignment.Center });
            }

            string tok = tokens[i];
            if (tok is "→" or "←" or "↑" or "↓")
            {
                string arrowData = tok switch
                {
                    "→" => "M 1,5 H 11.5 M 8,1.7 L 11.5,5 L 8,8.3",
                    "←" => "M 11.5,5 H 1 M 4.5,1.7 L 1,5 L 4.5,8.3",
                    "↑" => "M 5,11.5 V 1 M 1.7,4.5 L 5,1 L 8.3,4.5",
                    _ => "M 5,1 V 11.5 M 1.7,8 L 5,11.5 L 8.3,8"
                };
                bool horiz = tok is "→" or "←";
                double aw = horiz ? iconH * 1.25 : iconH * 0.88;
                double ah = horiz ? iconH * 0.86 : iconH * 1.15;
                var arrow = MakeGlyph(arrowData, aw, ah, new Thickness(0));
                tb.Inlines.Add(new InlineUIContainer(arrow) { BaselineAlignment = BaselineAlignment.Center });
            }
            else
            {
                tb.Inlines.Add(new Run(tok));
            }
        }
    }
}
