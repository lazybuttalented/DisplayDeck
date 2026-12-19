using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    // Placement in virtual desktop physical pixel coordinates (same space as rcMonitor)
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double AspectRatio => Image.PixelHeight > 0 ? (double)Image.PixelWidth / Image.PixelHeight : 1.0;
    public Rect Bounds => new(X, Y, Width, Height);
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

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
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
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.UriSource = new Uri(Path.GetFullPath(filePath), UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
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

    /// <summary>
    /// Composites each affected monitor's exact physical-resolution wallpaper PNG and applies it via IDesktopWallpaper.
    /// </summary>
    public static int ApplyWallpapers(IReadOnlyList<WallpaperMonitorInfo> monitors, IReadOnlyList<WallpaperLayer> layers)
    {
        if (monitors.Count == 0 || layers.Count == 0) return 0;

        string wpDir = Path.Combine(ProfileStore.DataDir, "wallpapers");
        Directory.CreateDirectory(wpDir);

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var generatedFiles = new List<(WallpaperMonitorInfo Monitor, string FilePath)>();

        foreach (var mon in monitors)
        {
            var intersecting = layers.Where(l =>
                (string.IsNullOrEmpty(l.OwnerGdiName) || string.Equals(l.OwnerGdiName, mon.GdiName, StringComparison.OrdinalIgnoreCase)) &&
                l.Bounds.IntersectsWith(mon.Bounds)).ToList();
            if (intersecting.Count == 0) continue;

            string outPath = Path.Combine(wpDir, $"display_{mon.Index}_{stamp}.png");
            RenderMonitorWallpaperPng(mon, intersecting, outPath);
            generatedFiles.Add((mon, outPath));
        }

        if (generatedFiles.Count == 0) return 0;

        int applied = 0;
        IDesktopWallpaper? dw = null;
        try
        {
            dw = (IDesktopWallpaper)new DesktopWallpaperCom();
            dw.SetPosition(DESKTOP_WALLPAPER_POSITION.DWPOS_FILL);
            foreach (var (mon, path) in generatedFiles)
            {
                if (!string.IsNullOrEmpty(mon.DesktopWallpaperMonitorId))
                {
                    dw.SetWallpaper(mon.DesktopWallpaperMonitorId, path);
                    applied++;
                }
            }
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[Wallpaper IDesktopWallpaper fallback] {ex.Message}");
        }
        finally
        {
            if (dw != null && Marshal.IsComObject(dw))
                try { Marshal.FinalReleaseComObject(dw); } catch { }
        }

        if (applied == 0)
        {
            // Fallback for single-monitor or environments without IDesktopWallpaper
            var primary = generatedFiles.FirstOrDefault(x => x.Monitor.IsPrimary);
            string targetFile = primary.FilePath ?? generatedFiles[0].FilePath;
            if (!SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, targetFile, SPIF_UPDATEINIFILE | SPIF_SENDWININICHANGE))
                throw new InvalidOperationException($"SystemParametersInfo(SPI_SETDESKWALLPAPER) failed (error {Marshal.GetLastWin32Error()})");
            applied = 1;
        }

        // Clean up older generated wallpaper PNGs so data/wallpapers stays tidy
        var keepSet = new HashSet<string>(generatedFiles.Select(x => Path.GetFullPath(x.FilePath)), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var oldFile in Directory.EnumerateFiles(wpDir, "display_*.png"))
            {
                if (!keepSet.Contains(Path.GetFullPath(oldFile)))
                {
                    try { File.Delete(oldFile); } catch { }
                }
            }
        }
        catch { }

        ProfileStore.Log($"[Wallpaper] Applied wallpaper to {applied} monitor(s).");
        return applied;
    }

    private static void RenderMonitorWallpaperPng(WallpaperMonitorInfo mon, IReadOnlyList<WallpaperLayer> layers, string outputPath)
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
