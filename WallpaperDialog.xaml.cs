using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class WallpaperDialog : Window
{
    private const double StagePadding = 38.0;
    private const double HandleSize = 10.0;
    private const double SnapThresholdCanvasPx = 8.0;

    private readonly List<WallpaperMonitorInfo> _monitors;
    private readonly List<WallpaperLayer> _layers = new();
    private readonly Dictionary<string, WallpaperPreviewOverlay> _liveOverlays = new(StringComparer.OrdinalIgnoreCase);

    private WallpaperMonitorInfo? _selectedMonitor;
    private WallpaperLayer? _selectedLayer;
    private string? _dropHighlightGdi;

    // Stage viewport projection (virtual desktop physical px -> StageCanvas DIPs)
    private double _deskMinX, _deskMinY, _deskW = 1, _deskH = 1;
    private double _stageScale = 1.0, _originX, _originY;

    // Active drag / resize state
    private bool _isDraggingMove;
    private string? _resizeCorner; // "TL" | "TR" | "BL" | "BR"
    private Point _dragStartCanvas;
    private Rect _dragStartDeskRect;
    private double? _activeGuideX;
    private double? _activeGuideY;

    private Popup? _monitorContextPopup;
    private bool _suppressLiveCheck;
    private bool _isClosing;

    public int AppliedMonitorCount { get; private set; }

    public WallpaperDialog()
    {
        InitializeComponent();

        _monitors = WallpaperService.GetActiveMonitors();
        _selectedMonitor = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
        ComputeDesktopBounds();

        TitleText.Text = L10n.T("wp.title");
        SubtitleText.Text = L10n.T("wp.sub");
        UploadBtn.Content = L10n.T("wp.upload");
        FitCoverBtn.Content = L10n.T("wp.fitCover");
        FitContainBtn.Content = L10n.T("wp.fitContain");
        ClearMonBtn.Content = L10n.T("wp.clearMon");
        SnapCheckText.Text = L10n.T("wp.snapCheck");
        LivePreviewCheckText.Text = L10n.T("wp.livePreviewCheck");
        ClearAllBtn.Content = L10n.T("wp.clearAll");
        CloseBtn.Content = L10n.T("wp.close");
        ApplyBtn.Content = L10n.T("wp.apply");

        UpdateInspectorState();

        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale);
            RedrawStage();
        };

        StageCanvas.MouseLeftButtonDown += (_, e) =>
        {
            CloseMonitorContextMenu();
            if (_selectedLayer != null && _selectedLayer.Bounds.Contains(CanvasToDesk(e.GetPosition(StageCanvas))))
            {
                StartMoveDrag(e.GetPosition(StageCanvas));
                e.Handled = true;
            }
        };

        Closed += (_, _) => CloseAllLiveOverlays();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseWithAnimation(false);
            }
        };
    }

    private void ComputeDesktopBounds(bool includeLayers = true)
    {
        if (_monitors.Count == 0)
        {
            _deskMinX = 0; _deskMinY = 0; _deskW = 1920; _deskH = 1080;
            return;
        }
        double minX = _monitors.Min(m => (double)m.Left);
        double minY = _monitors.Min(m => (double)m.Top);
        double maxX = _monitors.Max(m => (double)m.Right);
        double maxY = _monitors.Max(m => (double)m.Bottom);
        double baseW = Math.Max(1, maxX - minX);
        double baseH = Math.Max(1, maxY - minY);

        if (includeLayers && _layers.Count > 0)
        {
            // Expand stage view gently to keep all 4 corner resize handles reachable when an image overhangs a monitor edge
            double padLimitX = baseW * 0.42;
            double padLimitY = baseH * 0.42;
            foreach (var layer in _layers)
            {
                minX = Math.Min(minX, Math.Max(_monitors.Min(m => (double)m.Left) - padLimitX, layer.X));
                minY = Math.Min(minY, Math.Max(_monitors.Min(m => (double)m.Top) - padLimitY, layer.Y));
                maxX = Math.Max(maxX, Math.Min(_monitors.Max(m => (double)m.Right) + padLimitX, layer.X + layer.Width));
                maxY = Math.Max(maxY, Math.Min(_monitors.Max(m => (double)m.Bottom) + padLimitY, layer.Y + layer.Height));
            }
        }

        _deskMinX = minX;
        _deskMinY = minY;
        _deskW = Math.Max(1, maxX - minX);
        _deskH = Math.Max(1, maxY - minY);
    }

    private void UpdateStageProjection()
    {
        double w = StageCanvas.ActualWidth > 40 ? StageCanvas.ActualWidth : 600;
        double h = StageCanvas.ActualHeight > 40 ? StageCanvas.ActualHeight : 420;
        double availW = Math.Max(60, w - StagePadding * 2);
        double availH = Math.Max(60, h - StagePadding * 2);

        _stageScale = Math.Min(availW / _deskW, availH / _deskH);
        double drawW = _deskW * _stageScale;
        double drawH = _deskH * _stageScale;
        _originX = StagePadding + (availW - drawW) / 2.0;
        _originY = StagePadding + (availH - drawH) / 2.0;
    }

    private Point DeskToCanvas(double dx, double dy) =>
        new(_originX + (dx - _deskMinX) * _stageScale, _originY + (dy - _deskMinY) * _stageScale);

    private Rect DeskToCanvas(Rect r)
    {
        var tl = DeskToCanvas(r.X, r.Y);
        return new Rect(tl.X, tl.Y, r.Width * _stageScale, r.Height * _stageScale);
    }

    private Point CanvasToDesk(Point pt) =>
        new(_deskMinX + (pt.X - _originX) / _stageScale, _deskMinY + (pt.Y - _originY) / _stageScale);

    private WallpaperMonitorInfo? HitTestMonitorAtCanvas(Point canvasPt)
    {
        var deskPt = CanvasToDesk(canvasPt);
        return _monitors.FirstOrDefault(m => m.Bounds.Contains(deskPt));
    }

    private WallpaperLayer? FindLayerForMonitor(WallpaperMonitorInfo? mon)
    {
        if (mon == null) return null;
        return _layers.LastOrDefault(l => string.Equals(l.OwnerGdiName, mon.GdiName, StringComparison.OrdinalIgnoreCase))
            ?? _layers.LastOrDefault(l => l.Bounds.IntersectsWith(mon.Bounds));
    }

    private void LoadImageOntoMonitor(string filePath, WallpaperMonitorInfo targetMonitor)
    {
        try
        {
            var bmp = WallpaperService.LoadImageFrozen(filePath);
            var fitRect = WallpaperService.ComputeAutoFitRect(targetMonitor.Bounds, bmp.PixelWidth, bmp.PixelHeight, cover: true);

            // Replace existing layer owned by this monitor (if any) so repeated uploads stay clean
            var existing = _layers.FirstOrDefault(l => string.Equals(l.OwnerGdiName, targetMonitor.GdiName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.ImagePath = filePath;
                existing.Image = bmp;
                existing.X = fitRect.X;
                existing.Y = fitRect.Y;
                existing.Width = fitRect.Width;
                existing.Height = fitRect.Height;
                _selectedLayer = existing;
            }
            else
            {
                var layer = new WallpaperLayer
                {
                    ImagePath = filePath,
                    Image = bmp,
                    OwnerGdiName = targetMonitor.GdiName,
                    X = fitRect.X,
                    Y = fitRect.Y,
                    Width = fitRect.Width,
                    Height = fitRect.Height
                };
                _layers.Add(layer);
                _selectedLayer = layer;
            }

            _selectedMonitor = targetMonitor;
            ComputeDesktopBounds();
            UpdateInspectorState();
            RedrawStage();
            SyncAllLiveOverlays();
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), L10n.F("wp.invalidImage", ex.Message), AppDialogKind.Error);
        }
    }

    private void BrowseImageForMonitor(WallpaperMonitorInfo targetMonitor)
    {
        var ofd = new OpenFileDialog
        {
            Title = L10n.T("wp.browseTitle"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) == true)
            LoadImageOntoMonitor(ofd.FileName, targetMonitor);
    }

    private void FitSelectedLayer(bool cover)
    {
        if (_selectedLayer == null || _selectedMonitor == null) return;
        var rect = WallpaperService.ComputeAutoFitRect(_selectedMonitor.Bounds, _selectedLayer.Image.PixelWidth, _selectedLayer.Image.PixelHeight, cover);
        _selectedLayer.X = rect.X;
        _selectedLayer.Y = rect.Y;
        _selectedLayer.Width = rect.Width;
        _selectedLayer.Height = rect.Height;
        ComputeDesktopBounds();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void ClearMonitorLayer(WallpaperMonitorInfo? mon)
    {
        if (mon == null) return;
        var layer = FindLayerForMonitor(mon);
        if (layer == null) return;
        _layers.Remove(layer);
        if (_selectedLayer == layer) _selectedLayer = _layers.LastOrDefault();
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void UpdateInspectorState()
    {
        if (_selectedMonitor != null)
        {
            SelectedMonitorText.Text = L10n.F("wp.selectedMon",
                $"{_selectedMonitor.Index} · {_selectedMonitor.FriendlyName}",
                _selectedMonitor.Width,
                _selectedMonitor.Height);
            LivePreviewCheckText.Text = L10n.F("wp.livePreviewTarget", $"{_selectedMonitor.Index} · {_selectedMonitor.FriendlyName}");

            _suppressLiveCheck = true;
            LivePreviewCheckBox.IsEnabled = true;
            LivePreviewCheckBox.IsChecked = _liveOverlays.ContainsKey(_selectedMonitor.GdiName);
            _suppressLiveCheck = false;
        }
        else
        {
            SelectedMonitorText.Text = L10n.T("wp.noImageHint");
            LivePreviewCheckText.Text = L10n.T("wp.livePreviewCheck");
            LivePreviewCheckBox.IsEnabled = false;
        }

        bool hasLayer = _selectedLayer != null;
        FitCoverBtn.IsEnabled = hasLayer;
        FitContainBtn.IsEnabled = hasLayer;
        ClearMonBtn.IsEnabled = _selectedMonitor != null && FindLayerForMonitor(_selectedMonitor) != null;
        ClearAllBtn.IsEnabled = _layers.Count > 0;
        ApplyBtn.IsEnabled = _layers.Count > 0;

        if (_selectedLayer != null)
        {
            string fileName = System.IO.Path.GetFileName(_selectedLayer.ImagePath);
            double zoomPct = _selectedMonitor != null && _selectedMonitor.Width > 0
                ? (_selectedLayer.Width / _selectedMonitor.Width) * 100.0
                : 100.0;
            StatusHintText.Text = $"{fileName}\n{_selectedLayer.Image.PixelWidth}×{_selectedLayer.Image.PixelHeight} px · {zoomPct:0}%";
        }
        else
        {
            StatusHintText.Text = L10n.T("wp.noImageHint");
        }
    }

    // ==================== LIVE TARGET MONITOR PREVIEW OVERLAY ====================
    private void SetMonitorLivePreview(WallpaperMonitorInfo mon, bool enable)
    {
        if (enable)
        {
            if (!_liveOverlays.TryGetValue(mon.GdiName, out var overlay))
            {
                overlay = new WallpaperPreviewOverlay(mon, this);
                _liveOverlays[mon.GdiName] = overlay;
                overlay.Show();
            }
            overlay.SyncLayers(_layers);
            // Keep dialog comfortably on top of the preview overlay
            Activate();
        }
        else
        {
            if (_liveOverlays.Remove(mon.GdiName, out var overlay))
            {
                try { overlay.Close(); } catch { }
            }
        }

        UpdateInspectorState();
        RedrawStage();
    }

    private void SyncAllLiveOverlays()
    {
        foreach (var overlay in _liveOverlays.Values)
            overlay.SyncLayers(_layers);
    }

    private void CloseAllLiveOverlays()
    {
        foreach (var overlay in _liveOverlays.Values.ToList())
        {
            try { overlay.Close(); } catch { }
        }
        _liveOverlays.Clear();
    }

    // ==================== STAGE RENDERING (PROPORTIONAL MONITORS + CROP OVERFLOW + HANDLES + GUIDES) ====================
    private void RedrawStage()
    {
        UpdateStageProjection();
        StageCanvas.Children.Clear();

        if (_monitors.Count == 0) return;

        // 1. Background dim overflow rendering of all image layers (so cropped edges remain visible & easy to position)
        foreach (var layer in _layers)
        {
            var r = DeskToCanvas(layer.Bounds);
            var ghost = new Image
            {
                Source = layer.Image,
                Width = Math.Max(1, r.Width),
                Height = Math.Max(1, r.Height),
                Stretch = Stretch.Fill,
                Opacity = ReferenceEquals(layer, _selectedLayer) ? 0.34 : 0.16,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(ghost, BitmapScalingMode.Fant);
            Canvas.SetLeft(ghost, r.Left);
            Canvas.SetTop(ghost, r.Top);
            StageCanvas.Children.Add(ghost);
        }

        // 2. Render each active monitor cutout with crisp 100%-opacity clipped image layers + badge + in-monitor live preview checkbox
        foreach (var mon in _monitors)
        {
            var monCopy = mon;
            var mr = DeskToCanvas(mon.Bounds);
            bool isSel = ReferenceEquals(mon, _selectedMonitor);
            bool isDropHot = string.Equals(_dropHighlightGdi, mon.GdiName, StringComparison.OrdinalIgnoreCase);

            var monHost = new Grid
            {
                Width = Math.Max(20, mr.Width),
                Height = Math.Max(20, mr.Height),
                ClipToBounds = true,
                Background = ThemeService.FrozenBrush(ThemeService.IsDarkActive ? "#12151E" : "#181C26"),
                Cursor = FindLayerForMonitor(mon) != null ? Cursors.SizeAll : Cursors.Hand
            };
            var clipGeo = new RectangleGeometry(new Rect(0, 0, monHost.Width, monHost.Height), 5, 5);
            clipGeo.Freeze();
            monHost.Clip = clipGeo;

            // Clipped crisp image canvas inside this monitor (only layers targeting this monitor)
            var monImgCanvas = new Canvas { Width = monHost.Width, Height = monHost.Height, IsHitTestVisible = false };
            bool monHasImg = false;
            foreach (var layer in _layers)
            {
                if (!string.IsNullOrEmpty(layer.OwnerGdiName) &&
                    !string.Equals(layer.OwnerGdiName, mon.GdiName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!layer.Bounds.IntersectsWith(mon.Bounds)) continue;
                monHasImg = true;
                var lr = DeskToCanvas(layer.Bounds);
                var img = new Image
                {
                    Source = layer.Image,
                    Width = Math.Max(1, lr.Width),
                    Height = Math.Max(1, lr.Height),
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
                Canvas.SetLeft(img, lr.Left - mr.Left);
                Canvas.SetTop(img, lr.Top - mr.Top);
                monImgCanvas.Children.Add(img);
            }
            monHost.Children.Add(monImgCanvas);

            // Empty drop hint when no image covers this monitor
            if (!monHasImg)
            {
                var hintStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                hintStack.Children.Add(new TextBlock
                {
                    Text = mon.IsPrimary ? $"★ {mon.Index}" : $"{mon.Index}",
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeService.FrozenBrush("#94A3B8"),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                hintStack.Children.Add(new TextBlock
                {
                    Text = L10n.T("wp.dropHint"),
                    FontSize = 10,
                    Foreground = ThemeService.FrozenBrush("#64748B"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(6, 3, 6, 0),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                });
                monHost.Children.Add(hintStack);
            }

            // Top-left monitor label badge
            var topBadge = new Border
            {
                Background = ThemeService.FrozenBrush("#B80F172A"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6, 6, 0, 0),
                IsHitTestVisible = false
            };
            topBadge.Child = new TextBlock
            {
                Text = $"{(mon.IsPrimary ? "★ " : "")}{mon.Index} · {mon.Width}×{mon.Height}",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            monHost.Children.Add(topBadge);

            // In-monitor real-time preview toggle pill (bottom-left inside target monitor)
            if (mr.Width >= 92 && mr.Height >= 64)
            {
                bool isLiveOn = _liveOverlays.ContainsKey(mon.GdiName);
                var previewPill = new Border
                {
                    Background = ThemeService.FrozenBrush(isLiveOn ? "#D9434AF9" : "#B00F172A"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 3, 7, 3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(6, 0, 0, 6),
                    Cursor = Cursors.Hand
                };
                var miniCheck = new CheckBox
                {
                    IsChecked = isLiveOn,
                    Foreground = Brushes.White,
                    FontSize = 9.5,
                    Content = L10n.IsEnglish ? "Live Preview" : "实时预览"
                };
                miniCheck.Checked += (_, ev) => { ev.Handled = true; SetMonitorLivePreview(monCopy, true); };
                miniCheck.Unchecked += (_, ev) => { ev.Handled = true; SetMonitorLivePreview(monCopy, false); };
                previewPill.MouseLeftButtonDown += (_, ev) => ev.Handled = true;
                previewPill.Child = miniCheck;
                monHost.Children.Add(previewPill);
            }

            // Outer monitor frame border
            var frameBorder = new Border
            {
                Width = monHost.Width,
                Height = monHost.Height,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(isDropHot ? 2.5 : (isSel ? 2.0 : 1.2)),
                BorderBrush = isDropHot
                    ? ThemeService.FrozenBrush("#10B981")
                    : isSel
                        ? ThemeService.FrozenBrush("#434AF9")
                        : ThemeService.FrozenBrush("#64748B"),
                IsHitTestVisible = false
            };

            monHost.MouseLeftButtonDown += (_, ev) =>
            {
                CloseMonitorContextMenu();
                _selectedMonitor = monCopy;
                var hitLayer = FindLayerForMonitor(monCopy);
                if (hitLayer != null)
                {
                    _selectedLayer = hitLayer;
                    StartMoveDrag(ev.GetPosition(StageCanvas));
                }
                else
                {
                    UpdateInspectorState();
                    RedrawStage();
                }
                ev.Handled = true;
            };

            monHost.MouseRightButtonUp += (_, ev) =>
            {
                _selectedMonitor = monCopy;
                var hitLayer = FindLayerForMonitor(monCopy);
                if (hitLayer != null) _selectedLayer = hitLayer;
                UpdateInspectorState();
                RedrawStage();
                OpenMonitorContextMenu(monCopy, ev.GetPosition(StageCanvas));
                ev.Handled = true;
            };

            Canvas.SetLeft(monHost, mr.Left);
            Canvas.SetTop(monHost, mr.Top);
            StageCanvas.Children.Add(monHost);

            Canvas.SetLeft(frameBorder, mr.Left);
            Canvas.SetTop(frameBorder, mr.Top);
            StageCanvas.Children.Add(frameBorder);
        }

        // 3. Selected layer outline + interactive drag hit area + 4 corner resize handles
        if (_selectedLayer != null)
        {
            var sr = DeskToCanvas(_selectedLayer.Bounds);

            // Transparent drag surface over overflow area too (so user can grab image even outside monitor edges)
            var dragBox = new Border
            {
                Width = Math.Max(12, sr.Width),
                Height = Math.Max(12, sr.Height),
                Background = Brushes.Transparent,
                BorderBrush = ThemeService.FrozenBrush("#434AF9"),
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.SizeAll
            };
            // Let clicks on monitor checkboxes still pass through via HitTest only if outside monitors, OR keep dragBox non-occluding
            dragBox.IsHitTestVisible = false;
            Canvas.SetLeft(dragBox, sr.Left);
            Canvas.SetTop(dragBox, sr.Top);
            StageCanvas.Children.Add(dragBox);

            // Subtle dashed outline for crisp contrast on dark/light photos
            var dashBox = new Rectangle
            {
                Width = Math.Max(12, sr.Width),
                Height = Math.Max(12, sr.Height),
                Stroke = ThemeService.FrozenBrush("#CCFFFFFF"),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dashBox, sr.Left);
            Canvas.SetTop(dashBox, sr.Top);
            StageCanvas.Children.Add(dashBox);

            // 4 draggable corner handles (TL, TR, BL, BR)
            AddCornerHandle("TL", sr.Left, sr.Top, Cursors.SizeNWSE);
            AddCornerHandle("TR", sr.Right, sr.Top, Cursors.SizeNESW);
            AddCornerHandle("BL", sr.Left, sr.Bottom, Cursors.SizeNESW);
            AddCornerHandle("BR", sr.Right, sr.Bottom, Cursors.SizeNWSE);
        }

        // 4. Magnetic alignment guide lines (shown dynamically while snapping during drag/resize)
        if (_activeGuideX.HasValue)
        {
            double gx = DeskToCanvas(_activeGuideX.Value, 0).X;
            var lineX = new Line
            {
                X1 = gx, Y1 = 0, X2 = gx, Y2 = StageCanvas.ActualHeight,
                Stroke = ThemeService.FrozenBrush("#EC4899"),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false
            };
            StageCanvas.Children.Add(lineX);
        }
        if (_activeGuideY.HasValue)
        {
            double gy = DeskToCanvas(0, _activeGuideY.Value).Y;
            var lineY = new Line
            {
                X1 = 0, Y1 = gy, X2 = StageCanvas.ActualWidth, Y2 = gy,
                Stroke = ThemeService.FrozenBrush("#EC4899"),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false
            };
            StageCanvas.Children.Add(lineY);
        }
        if (_activeGuideX.HasValue && _activeGuideY.HasValue)
        {
            var pt = DeskToCanvas(_activeGuideX.Value, _activeGuideY.Value);
            var dot = new Ellipse
            {
                Width = 7, Height = 7,
                Fill = ThemeService.FrozenBrush("#EC4899"),
                Stroke = Brushes.White,
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, pt.X - 3.5);
            Canvas.SetTop(dot, pt.Y - 3.5);
            StageCanvas.Children.Add(dot);
        }
    }

    private void AddCornerHandle(string cornerTag, double cx, double cy, Cursor cursor)
    {
        var handle = new Border
        {
            Width = HandleSize + 6,
            Height = HandleSize + 6,
            Background = Brushes.Transparent,
            Cursor = cursor,
            Child = new Border
            {
                Width = HandleSize,
                Height = HandleSize,
                CornerRadius = new CornerRadius(HandleSize / 2.0),
                Background = Brushes.White,
                BorderBrush = ThemeService.FrozenBrush("#434AF9"),
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        handle.MouseLeftButtonDown += (_, ev) =>
        {
            if (_selectedLayer == null) return;
            CloseMonitorContextMenu();
            _resizeCorner = cornerTag;
            _isDraggingMove = false;
            _dragStartCanvas = ev.GetPosition(StageCanvas);
            _dragStartDeskRect = _selectedLayer.Bounds;
            StageCanvas.CaptureMouse();
            StageCanvas.MouseMove += StageCanvas_DragMove;
            StageCanvas.MouseLeftButtonUp += StageCanvas_DragEnd;
            ev.Handled = true;
        };

        Canvas.SetLeft(handle, cx - (HandleSize + 6) / 2.0);
        Canvas.SetTop(handle, cy - (HandleSize + 6) / 2.0);
        StageCanvas.Children.Add(handle);
    }

    // ==================== PANNING & CORNER SCALING WITH MAGNETIC SNAP ====================
    private void StartMoveDrag(Point canvasStartPt)
    {
        if (_selectedLayer == null) return;
        _isDraggingMove = true;
        _resizeCorner = null;
        _dragStartCanvas = canvasStartPt;
        _dragStartDeskRect = _selectedLayer.Bounds;
        StageCanvas.CaptureMouse();
        StageCanvas.MouseMove += StageCanvas_DragMove;
        StageCanvas.MouseLeftButtonUp += StageCanvas_DragEnd;
        UpdateInspectorState();
        RedrawStage();
    }

    private void StageCanvas_DragMove(object sender, MouseEventArgs e)
    {
        if (_selectedLayer == null || (!_isDraggingMove && _resizeCorner == null)) return;

        var cur = e.GetPosition(StageCanvas);
        double dxDesk = (cur.X - _dragStartCanvas.X) / _stageScale;
        double dyDesk = (cur.Y - _dragStartCanvas.Y) / _stageScale;

        bool snapOn = SnapCheckBox.IsChecked == true && (Keyboard.Modifiers & ModifierKeys.Alt) == 0;
        double snapThreshDesk = SnapThresholdCanvasPx / Math.Max(0.001, _stageScale);
        var monRects = _monitors.Select(m => m.Bounds).ToList();

        if (_isDraggingMove)
        {
            var candidate = new Rect(_dragStartDeskRect.X + dxDesk, _dragStartDeskRect.Y + dyDesk, _dragStartDeskRect.Width, _dragStartDeskRect.Height);
            if (snapOn)
            {
                var snapped = WallpaperService.ComputeSnappedMove(candidate, monRects, snapThreshDesk);
                _selectedLayer.X = snapped.X;
                _selectedLayer.Y = snapped.Y;
                _activeGuideX = snapped.GuideX;
                _activeGuideY = snapped.GuideY;
            }
            else
            {
                _selectedLayer.X = candidate.X;
                _selectedLayer.Y = candidate.Y;
                _activeGuideX = null;
                _activeGuideY = null;
            }
        }
        else if (_resizeCorner != null)
        {
            double minDeskW = Math.Max(120, 44.0 / Math.Max(0.001, _stageScale));
            double maxDeskW = _deskW * 6.0;
            var res = WallpaperService.ComputeSnappedResize(
                _dragStartDeskRect,
                _resizeCorner,
                dxDesk,
                dyDesk,
                _selectedLayer.AspectRatio,
                minDeskW,
                maxDeskW,
                monRects,
                snapOn,
                snapThreshDesk);
            _selectedLayer.X = res.Rect.X;
            _selectedLayer.Y = res.Rect.Y;
            _selectedLayer.Width = res.Rect.Width;
            _selectedLayer.Height = res.Rect.Height;
            _activeGuideX = res.GuideX;
            _activeGuideY = res.GuideY;
        }

        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void StageCanvas_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingMove = false;
        _resizeCorner = null;
        _activeGuideX = null;
        _activeGuideY = null;
        StageCanvas.MouseMove -= StageCanvas_DragMove;
        StageCanvas.MouseLeftButtonUp -= StageCanvas_DragEnd;
        if (StageCanvas.IsMouseCaptured) StageCanvas.ReleaseMouseCapture();
        ComputeDesktopBounds();
        RedrawStage();
    }

    private void Stage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_selectedLayer == null) return;
        double factor = e.Delta > 0 ? 1.08 : (1.0 / 1.08);
        double minW = Math.Max(120, 44.0 / Math.Max(0.001, _stageScale));
        double maxW = _deskW * 6.0;
        double newW = Math.Clamp(_selectedLayer.Width * factor, minW, maxW);
        double newH = newW / _selectedLayer.AspectRatio;
        double cx = _selectedLayer.X + _selectedLayer.Width / 2.0;
        double cy = _selectedLayer.Y + _selectedLayer.Height / 2.0;
        _selectedLayer.X = cx - newW / 2.0;
        _selectedLayer.Y = cy - newH / 2.0;
        _selectedLayer.Width = newW;
        _selectedLayer.Height = newH;
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
        e.Handled = true;
    }

    // ==================== EXTERNAL DRAG-AND-DROP ONTO MONITOR ====================
    private static string? ExtractDroppedImagePath(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return null;
        return files.FirstOrDefault(WallpaperService.IsSupportedImageFile);
    }

    private void Stage_DragOver(object sender, DragEventArgs e)
    {
        string? imgPath = ExtractDroppedImagePath(e);
        if (imgPath == null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;

        var mon = HitTestMonitorAtCanvas(e.GetPosition(StageCanvas)) ?? _selectedMonitor ?? _monitors.FirstOrDefault();
        string? nextHot = mon?.GdiName;
        if (!string.Equals(_dropHighlightGdi, nextHot, StringComparison.OrdinalIgnoreCase))
        {
            _dropHighlightGdi = nextHot;
            RedrawStage();
        }
    }

    private void Stage_DragLeave(object sender, DragEventArgs e)
    {
        if (_dropHighlightGdi != null)
        {
            _dropHighlightGdi = null;
            RedrawStage();
        }
    }

    private void Stage_Drop(object sender, DragEventArgs e)
    {
        _dropHighlightGdi = null;
        string? imgPath = ExtractDroppedImagePath(e);
        if (imgPath == null)
        {
            RedrawStage();
            return;
        }

        var mon = HitTestMonitorAtCanvas(e.GetPosition(StageCanvas)) ?? _selectedMonitor ?? _monitors.FirstOrDefault();
        if (mon != null)
            LoadImageOntoMonitor(imgPath, mon);
        else
            RedrawStage();
        e.Handled = true;
    }

    // ==================== RIGHT-CLICK CONTEXT MENU FOR MONITOR ====================
    private void CloseMonitorContextMenu()
    {
        if (_monitorContextPopup != null)
        {
            _monitorContextPopup.IsOpen = false;
            _monitorContextPopup = null;
        }
    }

    private void OpenMonitorContextMenu(WallpaperMonitorInfo mon, Point stagePos)
    {
        CloseMonitorContextMenu();

        var menuList = new StackPanel();
        bool hasImg = FindLayerForMonitor(mon) != null;

        Button MakeMenuItem(string text, Action onClick, bool danger = false)
        {
            var b = new Button
            {
                Style = (Style)FindResource(danger ? "CardPopupDangerItemBtn" : "CardPopupMenuItemBtn"),
                Content = new TextBlock
                {
                    Text = text,
                    FontSize = 12.5,
                    Foreground = danger
                        ? ThemeService.FrozenBrush(ThemeService.IsDarkActive ? "#F87171" : "#EF4444")
                        : (Brush)FindResource("TextPrimaryBrush")
                }
            };
            b.Click += (_, _) => { CloseMonitorContextMenu(); onClick(); };
            return b;
        }

        menuList.Children.Add(MakeMenuItem(L10n.T("wp.upload"), () => BrowseImageForMonitor(mon)));
        if (hasImg)
        {
            menuList.Children.Add(MakeMenuItem(L10n.T("wp.fitCover"), () => { _selectedMonitor = mon; _selectedLayer = FindLayerForMonitor(mon); FitSelectedLayer(true); }));
            menuList.Children.Add(MakeMenuItem(L10n.T("wp.fitContain"), () => { _selectedMonitor = mon; _selectedLayer = FindLayerForMonitor(mon); FitSelectedLayer(false); }));

            var div = new Border { Height = 1, Margin = new Thickness(4, 3, 4, 3) };
            div.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            menuList.Children.Add(div);

            menuList.Children.Add(MakeMenuItem(L10n.T("wp.clearMon"), () => ClearMonitorLayer(mon), danger: true));
        }

        var trans = new TranslateTransform(0, -4);
        var card = new Border
        {
            MinWidth = 152,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Opacity = 0,
            RenderTransform = trans,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = ThemeService.IsDarkActive ? 0.42 : 0.16, Color = Colors.Black },
            Child = menuList
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var popup = new Popup
        {
            PlacementTarget = StageCanvas,
            Placement = PlacementMode.Relative,
            HorizontalOffset = stagePos.X - 6,
            VerticalOffset = stagePos.Y - 6,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
            StaysOpen = false,
            Child = new Border { Padding = new Thickness(10), Background = Brushes.Transparent, Child = card }
        };
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_monitorContextPopup, popup))
                _monitorContextPopup = null;
        };

        _monitorContextPopup = popup;
        popup.IsOpen = true;

        var dur = TimeSpan.FromMilliseconds(130);
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = AnimationHelper.EaseOut });
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, 0, dur) { EasingFunction = AnimationHelper.EaseOut });
    }

    // ==================== BUTTON & CHECKBOX HANDLERS ====================
    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawStage();

    private void UploadBtn_Click(object sender, RoutedEventArgs e)
    {
        var mon = _selectedMonitor ?? _monitors.FirstOrDefault();
        if (mon != null) BrowseImageForMonitor(mon);
    }

    private void FitCover_Click(object sender, RoutedEventArgs e) => FitSelectedLayer(true);
    private void FitContain_Click(object sender, RoutedEventArgs e) => FitSelectedLayer(false);
    private void ClearMon_Click(object sender, RoutedEventArgs e) => ClearMonitorLayer(_selectedMonitor);

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        _layers.Clear();
        _selectedLayer = null;
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void SnapCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (SnapCheckBox.IsChecked != true)
        {
            _activeGuideX = null;
            _activeGuideY = null;
            RedrawStage();
        }
    }

    private void LivePreviewCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressLiveCheck || _selectedMonitor == null) return;
        SetMonitorLivePreview(_selectedMonitor, LivePreviewCheckBox.IsChecked == true);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_layers.Count == 0) return;
        try
        {
            ApplyBtn.IsEnabled = false;
            int count = WallpaperService.ApplyWallpapers(_monitors, _layers);
            AppliedMonitorCount = count;
            CloseAllLiveOverlays();
            CloseWithAnimation(true);
        }
        catch (Exception ex)
        {
            ApplyBtn.IsEnabled = true;
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), L10n.F("wp.applyError", ex.Message), AppDialogKind.Error);
        }
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseWithAnimation(false);

    private void CloseWithAnimation(bool result)
    {
        if (_isClosing) return;
        _isClosing = true;
        CloseMonitorContextMenu();
        CloseAllLiveOverlays();
        AnimationHelper.AnimateDialogClose(DialogCard, DialogScale, () =>
        {
            DialogResult = result;
            Close();
        });
    }
}
