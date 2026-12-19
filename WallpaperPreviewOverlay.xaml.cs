using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class WallpaperPreviewOverlay : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    public WallpaperMonitorInfo Monitor { get; }
    private readonly Window _hostDialog;
    private readonly Dictionary<string, Image> _layerImages = new();

    public WallpaperPreviewOverlay(WallpaperMonitorInfo monitor, Window hostDialog)
    {
        InitializeComponent();
        Monitor = monitor;
        _hostDialog = hostDialog;
        BadgeText.Text = $"{L10n.T("wp.liveOverlayBadge")} · {monitor.FriendlyName}";

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                PositionOnTargetMonitor(hwnd);
            }
        };

        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                PositionOnTargetMonitor(hwnd);
        };
    }

    public void PositionOnTargetMonitor(IntPtr hwnd)
    {
        // Place directly behind the WallpaperDialog (if on same screen) so the editor stays interactive on top
        IntPtr insertAfter = new WindowInteropHelper(_hostDialog).Handle;
        if (insertAfter == IntPtr.Zero) insertAfter = HWND_TOPMOST;

        SetWindowPos(hwnd, insertAfter, Monitor.Left, Monitor.Top, Monitor.Width, Monitor.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public void SyncLayers(IReadOnlyList<WallpaperLayer> layers)
    {
        double canvasW = ActualWidth > 1 ? ActualWidth : PreviewCanvas.ActualWidth;
        double canvasH = ActualHeight > 1 ? ActualHeight : PreviewCanvas.ActualHeight;
        if (canvasW <= 1 || canvasH <= 1)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            canvasW = Monitor.Width / Math.Max(0.5, dpi.DpiScaleX);
            canvasH = Monitor.Height / Math.Max(0.5, dpi.DpiScaleY);
        }

        double scaleX = canvasW / Monitor.Width;
        double scaleY = canvasH / Monitor.Height;

        var activeIds = new HashSet<string>();
        foreach (var layer in layers)
        {
            if (!string.IsNullOrEmpty(layer.OwnerGdiName) &&
                !string.Equals(layer.OwnerGdiName, Monitor.GdiName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!layer.Bounds.IntersectsWith(Monitor.Bounds)) continue;
            activeIds.Add(layer.Id);

            if (!_layerImages.TryGetValue(layer.Id, out var img))
            {
                img = new Image
                {
                    Source = layer.Image,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                _layerImages[layer.Id] = img;
                PreviewCanvas.Children.Add(img);
            }
            else if (!ReferenceEquals(img.Source, layer.Image))
            {
                img.Source = layer.Image;
            }

            img.Width = Math.Max(1, layer.Width * scaleX);
            img.Height = Math.Max(1, layer.Height * scaleY);
            Canvas.SetLeft(img, (layer.X - Monitor.Left) * scaleX);
            Canvas.SetTop(img, (layer.Y - Monitor.Top) * scaleY);
        }

        // Remove stale layers no longer intersecting this monitor
        var toRemove = new List<string>();
        foreach (var kv in _layerImages)
        {
            if (!activeIds.Contains(kv.Key))
            {
                PreviewCanvas.Children.Remove(kv.Value);
                toRemove.Add(kv.Key);
            }
        }
        foreach (var id in toRemove) _layerImages.Remove(id);
    }
}
