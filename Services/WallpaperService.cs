using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DisplayDeck.Services;

public sealed class WallpaperMonitorInfo
{
    public int Index { get; set; }
    public string GdiName { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public string DisplayIdentity { get; set; } = "";
    public string DesktopWallpaperMonitorId { get; set; } = "";
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public int Width => Math.Max(1, Right - Left);
    public int Height => Math.Max(1, Bottom - Top);
    public bool IsPrimary { get; set; }
    public Rect Bounds => new(Left, Top, Width, Height);
}

public sealed class WallpaperLayer
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public string ImagePath { get; set; } = "";
    public BitmapSource Image { get; set; } = null!;
    public string? OwnerGdiName { get; set; }
    public bool AllowCrossScreen { get; set; }
    public bool IsSystemCurrent { get; set; }

    // Placement in virtual desktop physical pixel coordinates (same space as rcMonitor)
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    internal WallpaperLayer Copy() => (WallpaperLayer)MemberwiseClone();
    public double AspectRatio => Image.PixelHeight > 0 ? (double)Image.PixelWidth / Image.PixelHeight : 1.0;
    public Rect Bounds => new(X, Y, Width, Height);
}

public sealed class CurrentWallpaperEntry
{
    public WallpaperMonitorInfo? Monitor { get; set; } // null means span across all monitors (DWPOS_SPAN)
    public string FilePath { get; set; } = "";
    public int Position { get; set; } = 4; // DWPOS_FILL default
}

public readonly record struct SnapMoveResult(double X, double Y, double? GuideX, double? GuideY);
public readonly record struct SnapResizeResult(Rect Rect, double? GuideX, double? GuideY);

public static class WallpaperService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDWININICHANGE = 0x02;

    private enum DESKTOP_WALLPAPER_POSITION
    {
        DWPOS_CENTER = 0,
        DWPOS_TILE = 1,
        DWPOS_STRETCH = 2,
        DWPOS_FIT = 3,
        DWPOS_FILL = 4,
        DWPOS_SPAN = 5
    }

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorID);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out RECT displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(DESKTOP_WALLPAPER_POSITION position);
        void GetPosition(out DESKTOP_WALLPAPER_POSITION position);
        void SetSlideshow(IntPtr items);
        void GetSlideshow(out IntPtr items);
        void SetSlideshowOptions(uint options, uint slideshowTick);
        void GetSlideshowOptions(out uint options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, uint direction);
        void GetStatus(out uint state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    [ComImport]
    [Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperCom { }

    public static List<WallpaperMonitorInfo> GetActiveMonitors()
    {
        var list = new List<WallpaperMonitorInfo>();
        List<Models.SavedPath> ccdPaths = new();
        try { ccdPaths = DisplayEngine.CaptureCurrentLayout(); } catch { }

        var dwIdsByRect = new Dictionary<(int L, int T, int R, int B), string>();
        IDesktopWallpaper? dw = null;
        try
        {
            dw = (IDesktopWallpaper)new DesktopWallpaperCom();
            dw.GetMonitorDevicePathCount(out uint cnt);
            for (uint i = 0; i < cnt; i++)
            {
                try
                {
                    dw.GetMonitorDevicePathAt(i, out string id);
                    if (!string.IsNullOrEmpty(id))
                    {
                        dw.GetMonitorRECT(id, out var rc);
                        dwIdsByRect[(rc.Left, rc.Top, rc.Right, rc.Bottom)] = id;
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            if (dw != null && Marshal.IsComObject(dw))
                try { Marshal.FinalReleaseComObject(dw); } catch { }
        }

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                var matched = ccdPaths.FirstOrDefault(p =>
                    p.SrcPosX == mi.rcMonitor.Left && p.SrcPosY == mi.rcMonitor.Top);

                string friendly = matched != null && !string.IsNullOrWhiteSpace(matched.MonitorName)
                    ? matched.MonitorName
                    : mi.szDevice.Replace(@"\\.\", "");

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

                dwIdsByRect.TryGetValue((mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom), out string? dwId);

                list.Add(new WallpaperMonitorInfo
                {
                    GdiName = mi.szDevice,
                    FriendlyName = friendly,
                    DesktopWallpaperMonitorId = dwId ?? "",
                    DisplayIdentity = string.Join("|", ccdPaths.Where(p =>
                        p.SrcPosX == mi.rcMonitor.Left && p.SrcPosY == mi.rcMonitor.Top)
                        .Select(p => p.MonitorDevicePath).OrderBy(id => id, StringComparer.OrdinalIgnoreCase)),
                    Left = mi.rcMonitor.Left,
                    Top = mi.rcMonitor.Top,
                    Right = mi.rcMonitor.Right,
                    Bottom = mi.rcMonitor.Bottom,
                    IsPrimary = (mi.dwFlags & 1) != 0
                });
            }
            return true;
        }, IntPtr.Zero);

        list = list.OrderBy(m => m.Left).ThenBy(m => m.Top).ToList();
        for (int i = 0; i < list.Count; i++) list[i].Index = i + 1;
        return list;
    }

    public static BitmapSource LoadImageFrozen(string filePath)
    {
        using var fs = new FileStream(Path.GetFullPath(filePath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.StreamSource = fs;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static bool LayerAppliesToMonitor(WallpaperLayer layer, WallpaperMonitorInfo mon)
    {
        if (!layer.Bounds.IntersectsWith(mon.Bounds)) return false;
        if (layer.AllowCrossScreen) return true;
        return string.IsNullOrEmpty(layer.OwnerGdiName)
            || string.Equals(layer.OwnerGdiName, mon.GdiName, StringComparison.OrdinalIgnoreCase);
    }

    public static List<WallpaperMonitorInfo> GetCoveredMonitors(WallpaperLayer layer, IReadOnlyList<WallpaperMonitorInfo> monitors) =>
        monitors.Where(m => LayerAppliesToMonitor(layer, m)).ToList();

    public static bool MoveLayerOrder(IList<WallpaperLayer> layers, WallpaperLayer layer, int delta)
    {
        int idx = layers.IndexOf(layer);
        if (idx < 0) return false;
        int target = Math.Clamp(idx + delta, 0, layers.Count - 1);
        if (target == idx) return false;
        layers.RemoveAt(idx);
        layers.Insert(target, layer);
        return true;
    }

    public static bool MoveLayerToEdge(IList<WallpaperLayer> layers, WallpaperLayer layer, bool toTop)
    {
        int idx = layers.IndexOf(layer);
        if (idx < 0) return false;
        int target = toTop ? layers.Count - 1 : 0;
        if (target == idx) return false;
        layers.RemoveAt(idx);
        layers.Insert(target, layer);
        return true;
    }

    /// <summary>
    /// Computes placement rect matching Windows DESKTOP_WALLPAPER_POSITION (0=Center, 1=Tile, 2=Stretch, 3=Fit, 4=Fill, 5=Span).
    /// </summary>
    public static Rect ComputeWindowsPositionRect(Rect targetBounds, double imgWidth, double imgHeight, int dwPosition)
    {
        if (imgWidth <= 0 || imgHeight <= 0 || targetBounds.Width <= 0 || targetBounds.Height <= 0)
            return targetBounds;

        return dwPosition switch
        {
            0 => new Rect(
                targetBounds.Left + (targetBounds.Width - imgWidth) / 2.0,
                targetBounds.Top + (targetBounds.Height - imgHeight) / 2.0,
                imgWidth,
                imgHeight),
            2 => targetBounds,
            3 => ComputeAutoFitRect(targetBounds, imgWidth, imgHeight, cover: false),
            _ => ComputeAutoFitRect(targetBounds, imgWidth, imgHeight, cover: true)
        };
    }

    private static string GetSpiWallpaperPath()
    {
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
                return sb.ToString().TrimEnd('\0');
        }
        catch { }
        return "";
    }

    /// <summary>
    /// Reads the active desktop wallpaper path(s) for all connected monitors via IDesktopWallpaper,
    /// with fallback to SPI_GETDESKWALLPAPER and Windows' TranscodedWallpaper cache.
    /// </summary>
    public static List<CurrentWallpaperEntry> GetCurrentWallpapers(IReadOnlyList<WallpaperMonitorInfo> monitors)
    {
        var entries = new List<CurrentWallpaperEntry>();
        if (monitors.Count == 0) return entries;

        int pos = (int)DESKTOP_WALLPAPER_POSITION.DWPOS_FILL;
        string globalPath = "";
        IDesktopWallpaper? dw = null;
        try
        {
            dw = (IDesktopWallpaper)new DesktopWallpaperCom();
            try { dw.GetPosition(out var dwPos); pos = (int)dwPos; } catch { }
            try { dw.GetWallpaper(null, out globalPath); } catch { globalPath = ""; }

            if (pos == (int)DESKTOP_WALLPAPER_POSITION.DWPOS_SPAN)
            {
                string spanPath = globalPath;
                if (string.IsNullOrWhiteSpace(spanPath) || !File.Exists(spanPath))
                {
                    foreach (var mon in monitors)
                    {
                        if (string.IsNullOrEmpty(mon.DesktopWallpaperMonitorId)) continue;
                        try
                        {
                            dw.GetWallpaper(mon.DesktopWallpaperMonitorId, out string p);
                            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) { spanPath = p; break; }
                        }
                        catch { }
                    }
                }
                if (string.IsNullOrWhiteSpace(spanPath) || !File.Exists(spanPath))
                    spanPath = ResolveFallbackWallpaperPath();

                if (!string.IsNullOrWhiteSpace(spanPath) && File.Exists(spanPath))
                {
                    entries.Add(new CurrentWallpaperEntry { Monitor = null, FilePath = spanPath, Position = pos });
                    return entries;
                }
            }

            foreach (var mon in monitors)
            {
                string monPath = "";
                bool queriedMonitor = false;
                if (!string.IsNullOrEmpty(mon.DesktopWallpaperMonitorId))
                {
                    try
                    {
                        dw.GetWallpaper(mon.DesktopWallpaperMonitorId, out monPath);
                        queriedMonitor = true;
                    }
                    catch { monPath = ""; }
                }

                if (string.IsNullOrWhiteSpace(monPath) || !File.Exists(monPath))
                {
                    if (!string.IsNullOrWhiteSpace(globalPath) && File.Exists(globalPath))
                        monPath = globalPath;
                    else if (!queriedMonitor)
                        monPath = ResolveFallbackWallpaperPath();
                }

                if (!string.IsNullOrWhiteSpace(monPath) && File.Exists(monPath))
                {
                    entries.Add(new CurrentWallpaperEntry
                    {
                        Monitor = mon,
                        FilePath = monPath,
                        Position = pos
                    });
                }
            }
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[Wallpaper GetCurrentWallpapers fallback] {ex.Message}");
            string fallback = ResolveFallbackWallpaperPath();
            if (!string.IsNullOrWhiteSpace(fallback) && File.Exists(fallback))
            {
                foreach (var mon in monitors)
                    entries.Add(new CurrentWallpaperEntry { Monitor = mon, FilePath = fallback, Position = pos });
            }
        }
        finally
        {
            if (dw != null && Marshal.IsComObject(dw))
                try { Marshal.FinalReleaseComObject(dw); } catch { }
        }

        return entries;
    }

    private static string ResolveFallbackWallpaperPath()
    {
        string spi = GetSpiWallpaperPath();
        if (!string.IsNullOrWhiteSpace(spi) && File.Exists(spi)) return spi;

        try
        {
            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded)) return transcoded;
        }
        catch { }

        return "";
    }

    /// <summary>
    /// Decodes current wallpapers into frozen WallpaperLayers (safe to run on a background thread).
    /// Deduplicates identical image file paths so shared wallpapers only decode once in memory.
    /// </summary>
    public static List<WallpaperLayer> LoadCurrentWallpaperLayers(IReadOnlyList<WallpaperMonitorInfo> monitors, bool strict = false)
    {
        var result = new List<WallpaperLayer>();
        if (monitors.Count == 0) return result;

        var entries = GetCurrentWallpapers(monitors);
        if (entries.Count == 0) return result;
        if (strict && entries.All(e => e.Monitor != null) && entries.Count != monitors.Count)
            throw new IOException(L10n.IsEnglish ? "Incomplete wallpaper snapshot." : "未能获取全部屏幕的壁纸。");

        var cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        Rect desktopUnion = new(
            monitors.Min(m => (double)m.Left),
            monitors.Min(m => (double)m.Top),
            monitors.Max(m => (double)m.Right) - monitors.Min(m => (double)m.Left),
            monitors.Max(m => (double)m.Bottom) - monitors.Min(m => (double)m.Top));

        foreach (var entry in entries)
        {
            try
            {
                string fullPath = Path.GetFullPath(entry.FilePath);
                if (!cache.TryGetValue(fullPath, out var bmp))
                {
                    bmp = LoadImageFrozen(fullPath);
                    cache[fullPath] = bmp;
                }

                if (entry.Monitor == null)
                {
                    // DWPOS_SPAN across all monitors
                    var rect = ComputeWindowsPositionRect(desktopUnion, bmp.PixelWidth, bmp.PixelHeight, entry.Position);
                    result.Add(new WallpaperLayer
                    {
                        ImagePath = fullPath,
                        Image = bmp,
                        OwnerGdiName = null,
                        AllowCrossScreen = true,
                        IsSystemCurrent = true,
                        X = rect.X,
                        Y = rect.Y,
                        Width = rect.Width,
                        Height = rect.Height
                    });
                }
                else
                {
                    var rect = ComputeWindowsPositionRect(entry.Monitor.Bounds, bmp.PixelWidth, bmp.PixelHeight, entry.Position);
                    result.Add(new WallpaperLayer
                    {
                        ImagePath = fullPath,
                        Image = bmp,
                        OwnerGdiName = entry.Monitor.GdiName,
                        AllowCrossScreen = false,
                        IsSystemCurrent = true,
                        X = rect.X,
                        Y = rect.Y,
                        Width = rect.Width,
                        Height = rect.Height
                    });
                }
            }
            catch (Exception ex)
            {
                if (strict) throw;
                ProfileStore.Log($"[Wallpaper auto-load skip] {ex.Message}");
            }
        }

        return result;
    }

    public static bool IsSupportedImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        string ext = Path.GetExtension(path);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Computes the auto-snapped placement rect that fits an image onto a target monitor
    /// (cover=true fills the entire monitor without black bars; cover=false fits cleanly inside).
    /// </summary>
    public static Rect ComputeAutoFitRect(Rect monitorBounds, double imgWidth, double imgHeight, bool cover = true)
    {
        if (imgWidth <= 0 || imgHeight <= 0 || monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
            return monitorBounds;

        double scaleX = monitorBounds.Width / imgWidth;
        double scaleY = monitorBounds.Height / imgHeight;
        double scale = cover ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);

        double w = imgWidth * scale;
        double h = imgHeight * scale;
        double x = monitorBounds.Left + (monitorBounds.Width - w) / 2.0;
        double y = monitorBounds.Top + (monitorBounds.Height - h) / 2.0;
        return new Rect(x, y, w, h);
    }

    private static IEnumerable<double> GetAxisAnchors(double start, double length)
    {
        yield return start;                     // Leading edge (corner)
        yield return start + length * 0.25;     // Quarter point
        yield return start + length * 0.50;     // Center / midpoint (二分点)
        yield return start + length * 0.75;     // Three-quarter point
        yield return start + length;            // Trailing edge (corner)
    }

    /// <summary>
    /// Snaps a dragged image rect to monitor edges, corners, centers, and half/quarter midpoints.
    /// </summary>
    public static SnapMoveResult ComputeSnappedMove(Rect movingRect, IReadOnlyList<Rect> monitorRects, double threshold)
    {
        double bestDx = 0;
        double bestAbsDx = threshold + 1;
        double? guideX = null;

        double[] imgXs = [movingRect.Left, movingRect.Left + movingRect.Width * 0.5, movingRect.Right];
        foreach (var mon in monitorRects)
        {
            foreach (double anchor in GetAxisAnchors(mon.Left, mon.Width))
            {
                foreach (double pt in imgXs)
                {
                    double delta = anchor - pt;
                    double abs = Math.Abs(delta);
                    if (abs <= threshold && abs < bestAbsDx)
                    {
                        bestAbsDx = abs;
                        bestDx = delta;
                        guideX = anchor;
                    }
                }
            }
        }

        double bestDy = 0;
        double bestAbsDy = threshold + 1;
        double? guideY = null;

        double[] imgYs = [movingRect.Top, movingRect.Top + movingRect.Height * 0.5, movingRect.Bottom];
        foreach (var mon in monitorRects)
        {
            foreach (double anchor in GetAxisAnchors(mon.Top, mon.Height))
            {
                foreach (double pt in imgYs)
                {
                    double delta = anchor - pt;
                    double abs = Math.Abs(delta);
                    if (abs <= threshold && abs < bestAbsDy)
                    {
                        bestAbsDy = abs;
                        bestDy = delta;
                        guideY = anchor;
                    }
                }
            }
        }

        return new SnapMoveResult(
            movingRect.X + (guideX.HasValue ? bestDx : 0),
            movingRect.Y + (guideY.HasValue ? bestDy : 0),
            guideX,
            guideY);
    }

    /// <summary>
    /// Performs aspect-ratio-locked corner resizing anchored to the opposite corner,
    /// with optional magnetic snapping of the moving corner edges to monitor anchors.
    /// </summary>
    public static SnapResizeResult ComputeSnappedResize(
        Rect startRect,
        string corner,
        double dx,
        double dy,
        double aspectRatio,
        double minWidth,
        double maxWidth,
        IReadOnlyList<Rect> monitorRects,
        bool snapEnabled,
        double snapThreshold)
    {
        if (aspectRatio <= 0) aspectRatio = 1.0;

        bool dragLeft = corner is "TL" or "BL";
        bool dragTop = corner is "TL" or "TR";

        double anchorX = dragLeft ? startRect.Right : startRect.Left;
        double anchorY = dragTop ? startRect.Bottom : startRect.Top;

        double rawEdgeX = (dragLeft ? startRect.Left : startRect.Right) + dx;
        double rawEdgeY = (dragTop ? startRect.Top : startRect.Bottom) + dy;

        double rawW = Math.Abs(rawEdgeX - anchorX);
        double rawH = Math.Abs(rawEdgeY - anchorY);

        // Lock aspect ratio using the dominant axis delta for smooth natural corner dragging
        double wFromX = rawW;
        double wFromY = rawH * aspectRatio;
        double newW = Math.Abs(dx) >= Math.Abs(dy) * aspectRatio ? wFromX : wFromY;
        newW = Math.Clamp(newW, minWidth, maxWidth);
        double newH = newW / aspectRatio;

        double? guideX = null;
        double? guideY = null;

        if (snapEnabled && monitorRects.Count > 0)
        {
            double edgeX = dragLeft ? anchorX - newW : anchorX + newW;
            double edgeY = dragTop ? anchorY - newH : anchorY + newH;

            double bestDist = snapThreshold + 1;
            double? snappedW = null;

            foreach (var mon in monitorRects)
            {
                foreach (double ax in GetAxisAnchors(mon.Left, mon.Width))
                {
                    double dist = Math.Abs(ax - edgeX);
                    if (dist <= snapThreshold && dist < bestDist)
                    {
                        double candidateW = dragLeft ? anchorX - ax : ax - anchorX;
                        if (candidateW >= minWidth && candidateW <= maxWidth)
                        {
                            bestDist = dist;
                            snappedW = candidateW;
                            guideX = ax;
                            guideY = null;
                        }
                    }
                }
                foreach (double ay in GetAxisAnchors(mon.Top, mon.Height))
                {
                    double dist = Math.Abs(ay - edgeY);
                    if (dist <= snapThreshold && dist < bestDist)
                    {
                        double candidateH = dragTop ? anchorY - ay : ay - anchorY;
                        double candidateW = candidateH * aspectRatio;
                        if (candidateW >= minWidth && candidateW <= maxWidth)
                        {
                            bestDist = dist;
                            snappedW = candidateW;
                            guideY = ay;
                            guideX = null;
                        }
                    }
                }
            }

            if (snappedW.HasValue)
            {
                newW = snappedW.Value;
                newH = newW / aspectRatio;
            }
        }

        double finalX = dragLeft ? anchorX - newW : anchorX;
        double finalY = dragTop ? anchorY - newH : anchorY;
        return new SnapResizeResult(new Rect(finalX, finalY, newW, newH), guideX, guideY);
    }

    internal sealed record WallpaperResult(int Applied, List<string> Issues);

    internal static Task<WallpaperResult> ApplyAsync(IReadOnlyList<WallpaperMonitorInfo> monitors,
        IReadOnlyList<WallpaperLayer> layers)
    {
        var snapshot = layers.Select(l => l.Copy()).ToList();
        if (snapshot.Any(l => !l.Image.IsFrozen)) throw new InvalidOperationException("Unfrozen wallpaper image");
        var screens = monitors.ToArray();
        var completion = new TaskCompletionSource<WallpaperResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(ApplyWallpapers(screens, snapshot)); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Wallpaper renderer" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static string DeviceKey(string identity) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(identity.ToUpperInvariant())))[..24];

    internal static bool CanClean(string path, string directory, string key, HashSet<string> referenced)
    {
        string full = Path.GetFullPath(path);
        string file = Path.GetFileNameWithoutExtension(full);
        string prefix = $"display_{key}_";
        return string.Equals(Path.GetDirectoryName(full), directory, StringComparison.OrdinalIgnoreCase)
            && !referenced.Contains(full) && full.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(file[prefix.Length..], "N", out _);
    }

    internal static WallpaperResult WriteScreens(List<(string Id, string Path, string Name)> outputs,
        Func<string, string> get, Action<string, string> set)
    {
        int applied = 0;
        var errors = new List<string>();
        foreach (var (id, path, name) in outputs)
        {
            if (string.IsNullOrEmpty(id) || outputs.Count(o => o.Id == id) != 1)
            {
                errors.Add(name + (L10n.IsEnglish ? " missing or ambiguous ID" : " 设备标识缺失或重复"));
                continue;
            }
            try
            {
                set(id, path);
                if (string.Equals(get(id), path, StringComparison.OrdinalIgnoreCase)) applied++;
                else errors.Add(name + (L10n.IsEnglish ? " not confirmed" : " 未能确认"));
            }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }
        return new(applied, errors);
    }

    private static WallpaperResult ApplyWallpapers(IReadOnlyList<WallpaperMonitorInfo> monitors,
        IReadOnlyList<WallpaperLayer> layers)
    {
        if (!SameScreens(monitors, GetActiveMonitors()))
            throw new InvalidOperationException(L10n.IsEnglish ? "Displays changed. Reopen the editor." : "显示器已变化，请重新打开编辑器。");
        string dir = Path.Combine(ProfileStore.DataDir, "wallpapers");
        Directory.CreateDirectory(dir);
        var outputs = new List<(string Id, string Path, string Name)>();
        foreach (var mon in monitors)
        {
            var visible = layers.Where(l => LayerAppliesToMonitor(l, mon)).ToList();
            if (visible.Count == 0) continue;
            string id = mon.DesktopWallpaperMonitorId;
            string key = DeviceKey(id.Length > 0 ? id : mon.GdiName);
            string path = Path.Combine(dir, $"display_{key}_{Guid.NewGuid():N}.png");
            RenderMonitorWallpaperPng(mon, visible, path);
            outputs.Add((id, path, mon.FriendlyName));
        }
        if (outputs.Count == 0) return new(0, [L10n.IsEnglish ? "No layer covers a display." : "没有图层覆盖屏幕。"]);

        IDesktopWallpaper? dw = null;
        try
        {
            if (!SameScreens(monitors, GetActiveMonitors()))
                throw new InvalidOperationException(L10n.IsEnglish ? "Displays changed. Reopen the editor." : "显示器已变化，请重新打开编辑器。");
            dw = (IDesktopWallpaper)new DesktopWallpaperCom();
            string Read(string id) { dw.GetWallpaper(id, out string value); return value; }
            // Position is global. Never change it for a subset of screens.
            if (outputs.Count == monitors.Count && outputs.All(o => o.Id.Length > 0))
                dw.SetPosition(DESKTOP_WALLPAPER_POSITION.DWPOS_FILL);
            var result = WriteScreens(outputs, Read, dw.SetWallpaper);
            if (result.Issues.Count > 0 && monitors.Count == 1 && outputs[0].Id.Length == 0)
                return ApplySingle(outputs[0].Path);
            if (result.Issues.Count > 0) return result;

            try
            {
                dw.GetMonitorDevicePathCount(out var count);
                var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (uint i = 0; i < count; i++)
                {
                    dw.GetMonitorDevicePathAt(i, out string id);
                    seen.Add(id);
                    var current = Read(id);
                    if (string.IsNullOrWhiteSpace(current)) return result;
                    referenced.Add(Path.GetFullPath(current));
                }
                if (monitors.Any(m => !seen.Contains(m.DesktopWallpaperMonitorId)) ||
                    outputs.Any(o => !referenced.Contains(o.Path))) return result;
                foreach (var output in outputs)
                {
                    string key = DeviceKey(output.Id);
                    foreach (var old in Directory.EnumerateFiles(dir, $"display_{key}_*.png"))
                        if (CanClean(old, dir, key, referenced)) File.Delete(old);
                }
            }
            catch (Exception ex) { ProfileStore.Log($"[Wallpaper cleanup skipped] {ex.Message}"); }
            return result;
        }
        catch (COMException) when (monitors.Count == 1) { return ApplySingle(outputs[0].Path); }
        finally { if (dw != null && Marshal.IsComObject(dw)) Marshal.FinalReleaseComObject(dw); }
    }

    private static WallpaperResult ApplySingle(string path)
    {
        if (!SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, path, SPIF_UPDATEINIFILE | SPIF_SENDWININICHANGE))
            throw new InvalidOperationException($"SPI_SETDESKWALLPAPER ({Marshal.GetLastWin32Error()})");
        return string.Equals(GetSpiWallpaperPath(), path, StringComparison.OrdinalIgnoreCase)
            ? new(1, []) : new(0, [L10n.IsEnglish ? "Wallpaper not confirmed" : "未能确认壁纸"]);
    }

    internal static bool SameScreens(IReadOnlyList<WallpaperMonitorInfo> a, IReadOnlyList<WallpaperMonitorInfo> b) =>
        a.Count == b.Count && a.All(x => b.Count(y => x.GdiName == y.GdiName &&
            x.DisplayIdentity == y.DisplayIdentity && x.DesktopWallpaperMonitorId == y.DesktopWallpaperMonitorId && x.Bounds == y.Bounds &&
            x.IsPrimary == y.IsPrimary) == 1);

    internal static void RenderMonitorWallpaperPng(WallpaperMonitorInfo mon, IReadOnlyList<WallpaperLayer> layers, string outputPath)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);

        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(ThemeService.FrozenBrush("#0B0E14"), null, new Rect(0, 0, mon.Width, mon.Height));
            foreach (var layer in layers)
            {
                var relRect = new Rect(
                    layer.X - mon.Left,
                    layer.Y - mon.Top,
                    layer.Width,
                    layer.Height);
                dc.DrawImage(layer.Image, relRect);
            }
        }

        var rtb = new RenderTargetBitmap(mon.Width, mon.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }
}
