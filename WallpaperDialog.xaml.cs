using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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

    private enum AddImageMode
    {
        Smart,
        ReplaceMonitor,
        NewLayer
    }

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
    private bool _suppressCrossCheck;
    private bool _isClosing;
    private bool _applying;
    private bool _isLoadingCurrent;
    private int _loadGeneration;

    public int AppliedMonitorCount { get; private set; }

    public WallpaperDialog() : this(autoLoadCurrent: true) { }

    internal WallpaperDialog(bool autoLoadCurrent, List<WallpaperMonitorInfo>? customMonitors = null)
    {
        InitializeComponent();

        _monitors = customMonitors ?? WallpaperService.GetActiveMonitors();
        _selectedMonitor = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
        ComputeDesktopBounds();

        TitleText.Text = L10n.T("wp.title");
        SubtitleText.Text = L10n.T("wp.sub");
        UploadBtn.Content = L10n.T("wp.upload");
        AddLayerBtn.Content = L10n.T("wp.addLayer");
        FitCoverBtn.Content = L10n.T("wp.fitCover");
        FitContainBtn.Content = L10n.T("wp.fitContain");
        LayersOrderHintText.Text = L10n.T("wp.layersOrderHint");
        CrossScreenCheckText.Text = L10n.T("wp.crossScreenCheck");
        SnapCheckText.Text = L10n.T("wp.snapCheck");
        LivePreviewCheckText.Text = L10n.T("wp.livePreviewCheck");
        ReloadCurrentBtn.Content = L10n.T("wp.reloadCurrent");
        ClearAllBtn.Content = L10n.T("wp.clearAll");
        CloseBtn.Content = L10n.T("wp.close");
        ApplyBtn.Content = L10n.T("wp.apply");

        UpdateInspectorState();

        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale);
            RedrawStage();
            if (autoLoadCurrent)
                _ = LoadCurrentWallpapersAsync(onlyIfEmpty: true);
        };

        StageCanvas.MouseLeftButtonDown += (_, e) =>
        {
            CloseMonitorContextMenu();
            var canvasPt = e.GetPosition(StageCanvas);
            var deskPt = CanvasToDesk(canvasPt);
            var hitLayer = HitTestTopLayerAt(deskPt, mon: null);
            if (hitLayer != null)
            {
                SelectLayer(hitLayer, syncMonitor: false);
                StartMoveDrag(canvasPt);
                e.Handled = true;
            }
        };

        Closing += (_, e) => e.Cancel = _applying;
        Closed += (_, _) =>
        {
            _isClosing = true;
            _loadGeneration++;
            CloseAllLiveOverlays();
            _layers.Clear();
            _selectedLayer = null;
            StageCanvas.Children.Clear();
            LayersListPanel.Children.Clear();
        };

        PreviewKeyDown += OnDialogPreviewKeyDown;
    }

    private void OnDialogPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithAnimation(false);
            return;
        }

        if (_selectedLayer == null) return;

        if (e.Key == Key.Delete)
        {
            RemoveLayer(_selectedLayer);
            e.Handled = true;
            return;
        }

        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 24.0 : 4.0;
        double dx = 0, dy = 0;
        if (e.Key == Key.Left) dx = -step;
        else if (e.Key == Key.Right) dx = step;
        else if (e.Key == Key.Up) dy = -step;
        else if (e.Key == Key.Down) dy = step;
        else return;

        CancelReload();
        _selectedLayer.X += dx;
        _selectedLayer.Y += dy;
        _selectedLayer.IsSystemCurrent = false;
        ComputeDesktopBounds();
        UpdateInspectorState(rebuildLayers: true);
        RedrawStage();
        SyncAllLiveOverlays();
        e.Handled = true;
    }

    private void CancelReload()
    {
        if (!_isLoadingCurrent) return;
        _loadGeneration++;
        _isLoadingCurrent = false;
        ReloadCurrentBtn.IsEnabled = true;
        UpdateInspectorState();
    }

    internal async Task LoadCurrentWallpapersAsync(bool onlyIfEmpty,
        Func<Task<List<WallpaperLayer>>>? load = null)
    {
        if (_monitors.Count == 0) return;

        int gen = ++_loadGeneration;
        _isLoadingCurrent = true;
        ReloadCurrentBtn.IsEnabled = false;
        UpdateInspectorState();
        RedrawStage();

        List<WallpaperLayer> loaded;
        try
        {
            var monitorsSnapshot = _monitors.ToList();
            loaded = await (load?.Invoke() ??
                Task.Run(() => WallpaperService.LoadCurrentWallpaperLayers(monitorsSnapshot, strict: !onlyIfEmpty)));
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[WallpaperDialog auto-load] {ex.Message}");
            loaded = new List<WallpaperLayer>();
        }

        if (_isClosing || gen != _loadGeneration) return;

        _isLoadingCurrent = false;
        ReloadCurrentBtn.IsEnabled = true;

        if ((onlyIfEmpty && _layers.Count > 0) || loaded.Count == 0)
        {
            if (!onlyIfEmpty) AppDialog.Alert(this, L10n.T("dlg.errorTitle"),
                L10n.IsEnglish ? "Could not read current wallpapers. Edits retained." : "未能读取当前壁纸，已保留编辑内容。", AppDialogKind.Warning);
            UpdateInspectorState();
            return;
        }

        _layers.Clear();
        _layers.AddRange(loaded);
        _selectedLayer = FindTopLayerForMonitor(_selectedMonitor) ?? _layers.LastOrDefault();

        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    internal void LoadTestLayers(IEnumerable<WallpaperLayer> layers, WallpaperLayer? selected = null)
    {
        _layers.Clear();
        _layers.AddRange(layers);
        _selectedLayer = selected ?? _layers.LastOrDefault();
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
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
        double w = StageCanvas.ActualWidth > 40 ? StageCanvas.ActualWidth : 660;
        double h = StageCanvas.ActualHeight > 40 ? StageCanvas.ActualHeight : 460;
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

    private WallpaperLayer? HitTestTopLayerAt(Point deskPt, WallpaperMonitorInfo? mon)
    {
        if (mon != null)
        {
            for (int i = _layers.Count - 1; i >= 0; i--)
            {
                var l = _layers[i];
                if (WallpaperService.LayerAppliesToMonitor(l, mon) && l.Bounds.Contains(deskPt))
                    return l;
            }
            return null;
        }

        // Outside monitor frames: prefer currently selected layer's overflow ghost first, then topmost layer ghost
        if (_selectedLayer != null && _selectedLayer.Bounds.Contains(deskPt))
            return _selectedLayer;

        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            if (_layers[i].Bounds.Contains(deskPt))
                return _layers[i];
        }
        return null;
    }

    private WallpaperLayer? FindTopLayerForMonitor(WallpaperMonitorInfo? mon)
    {
        if (mon == null) return null;
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            if (WallpaperService.LayerAppliesToMonitor(_layers[i], mon))
                return _layers[i];
        }
        return null;
    }

    private WallpaperMonitorInfo? FindOwnerMonitor(WallpaperLayer layer)
    {
        if (string.IsNullOrEmpty(layer.OwnerGdiName)) return null;
        return _monitors.FirstOrDefault(m => string.Equals(m.GdiName, layer.OwnerGdiName, StringComparison.OrdinalIgnoreCase));
    }

    private void SelectLayer(WallpaperLayer? layer, bool syncMonitor = true)
    {
        _selectedLayer = layer;
        if (syncMonitor && layer != null)
        {
            var owner = FindOwnerMonitor(layer) ?? WallpaperService.GetCoveredMonitors(layer, _monitors).FirstOrDefault();
            if (owner != null) _selectedMonitor = owner;
        }
        UpdateInspectorState();
        RedrawStage();
    }

    private async Task LoadImageOntoMonitor(string filePath, WallpaperMonitorInfo targetMonitor, AddImageMode mode)
    {
        try
        {
            CancelReload();
            IsEnabled = false;
            if (_isClosing) return;
            var bmp = await Task.Run(() => WallpaperService.LoadImageFrozen(filePath));
            if (_isClosing) return;
            var fitRect = WallpaperService.ComputeAutoFitRect(targetMonitor.Bounds, bmp.PixelWidth, bmp.PixelHeight, cover: true);

            WallpaperLayer? toReplace = mode switch
            {
                AddImageMode.Smart => _layers.LastOrDefault(l =>
                    l.IsSystemCurrent &&
                    !l.AllowCrossScreen &&
                    string.Equals(l.OwnerGdiName, targetMonitor.GdiName, StringComparison.OrdinalIgnoreCase)),
                AddImageMode.ReplaceMonitor => _layers.LastOrDefault(l =>
                    string.Equals(l.OwnerGdiName, targetMonitor.GdiName, StringComparison.OrdinalIgnoreCase)),
                _ => null
            };

            if (toReplace != null)
            {
                toReplace.ImagePath = filePath;
                toReplace.Image = bmp;
                toReplace.OwnerGdiName = targetMonitor.GdiName;
                toReplace.IsSystemCurrent = false;
                toReplace.X = fitRect.X;
                toReplace.Y = fitRect.Y;
                toReplace.Width = fitRect.Width;
                toReplace.Height = fitRect.Height;
                _selectedLayer = toReplace;
            }
            else
            {
                var layer = new WallpaperLayer
                {
                    ImagePath = filePath,
                    Image = bmp,
                    OwnerGdiName = targetMonitor.GdiName,
                    AllowCrossScreen = false,
                    IsSystemCurrent = false,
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
        finally { IsEnabled = true; }
    }

    private async void BrowseImageForMonitor(WallpaperMonitorInfo targetMonitor, AddImageMode mode)
    {
        var ofd = new OpenFileDialog
        {
            Title = L10n.T("wp.browseTitle"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff|All Files (*.*)|*.*",
            Multiselect = true
        };
        if (ofd.ShowDialog(this) == true && ofd.FileNames.Length > 0)
        {
            for (int i = 0; i < ofd.FileNames.Length; i++)
            {
                var effectiveMode = i == 0 ? mode : AddImageMode.NewLayer;
                await LoadImageOntoMonitor(ofd.FileNames[i], targetMonitor, effectiveMode);
            }
        }
    }

    private void FitSelectedLayer(bool cover)
    {
        if (_selectedLayer == null) return;
        var targetMon = _selectedMonitor ?? FindOwnerMonitor(_selectedLayer) ?? _monitors.FirstOrDefault();
        if (targetMon == null) return;

        var rect = WallpaperService.ComputeAutoFitRect(targetMon.Bounds, _selectedLayer.Image.PixelWidth, _selectedLayer.Image.PixelHeight, cover);
        CancelReload();
        _selectedLayer.X = rect.X;
        _selectedLayer.Y = rect.Y;
        _selectedLayer.Width = rect.Width;
        _selectedLayer.Height = rect.Height;
        _selectedLayer.IsSystemCurrent = false;
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void SetLayerCrossScreen(WallpaperLayer layer, bool allowCrossScreen)
    {
        if (layer.AllowCrossScreen == allowCrossScreen) return;
        CancelReload();
        layer.AllowCrossScreen = allowCrossScreen;
        layer.IsSystemCurrent = false;
        if (!allowCrossScreen && string.IsNullOrEmpty(layer.OwnerGdiName))
        {
            var fallbackMon = _selectedMonitor ?? _monitors.FirstOrDefault(m => layer.Bounds.IntersectsWith(m.Bounds)) ?? _monitors.FirstOrDefault();
            layer.OwnerGdiName = fallbackMon?.GdiName;
        }
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void MoveLayerOrder(WallpaperLayer layer, int delta)
    {
        if (!WallpaperService.MoveLayerOrder(_layers, layer, delta)) return;
        CancelReload();
        _selectedLayer = layer;
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void MoveLayerToEdge(WallpaperLayer layer, bool toTop)
    {
        if (!WallpaperService.MoveLayerToEdge(_layers, layer, toTop)) return;
        CancelReload();
        _selectedLayer = layer;
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void RemoveLayer(WallpaperLayer? layer)
    {
        if (layer == null) return;
        int idx = _layers.IndexOf(layer);
        if (idx < 0) return;
        CancelReload();
        _layers.RemoveAt(idx);
        if (ReferenceEquals(_selectedLayer, layer))
            _selectedLayer = _layers.Count > 0 ? _layers[Math.Min(idx, _layers.Count - 1)] : null;
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void UpdateInspectorState(bool rebuildLayers = true)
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
        ClearAllBtn.IsEnabled = _layers.Count > 0;
        ApplyBtn.IsEnabled = _layers.Count > 0;

        _suppressCrossCheck = true;
        CrossScreenCheckBox.IsEnabled = hasLayer;
        CrossScreenCheckBox.IsChecked = _selectedLayer?.AllowCrossScreen == true;
        _suppressCrossCheck = false;

        LayersHeaderText.Text = L10n.F("wp.layersHeader", _layers.Count);

        if (rebuildLayers)
            RebuildLayerList();

        if (_selectedLayer != null)
        {
            string label = GetLayerDisplayTitle(_selectedLayer);
            var refMon = _selectedMonitor ?? FindOwnerMonitor(_selectedLayer) ?? _monitors.FirstOrDefault();
            double zoomPct = refMon != null && refMon.Width > 0
                ? (_selectedLayer.Width / refMon.Width) * 100.0
                : 100.0;
            string scopeTag = GetLayerScopeBadge(_selectedLayer, out _);
            StatusHintText.Text = $"{label}\n{_selectedLayer.Image.PixelWidth}×{_selectedLayer.Image.PixelHeight} px · {zoomPct:0}% · {scopeTag}";
        }
        else
        {
            StatusHintText.Text = L10n.T("wp.noImageHint");
        }
    }

    private string GetLayerDisplayTitle(WallpaperLayer layer)
    {
        if (layer.IsSystemCurrent)
        {
            var owner = FindOwnerMonitor(layer);
            return owner != null
                ? L10n.F("wp.currentTag", owner.Index)
                : L10n.T("wp.currentSpanTag");
        }
        string name = System.IO.Path.GetFileName(layer.ImagePath);
        return string.IsNullOrWhiteSpace(name) ? "Image" : name;
    }

    private string GetLayerScopeBadge(WallpaperLayer layer, out bool isMultiSpan)
    {
        var covered = WallpaperService.GetCoveredMonitors(layer, _monitors);
        if (layer.AllowCrossScreen)
        {
            isMultiSpan = covered.Count > 1;
            if (covered.Count > 0)
            {
                string nums = string.Join("+", covered.Select(m => m.Index));
                return L10n.F("wp.spanScreensTag", nums);
            }
            return L10n.T("wp.spanUnusedTag");
        }

        isMultiSpan = false;
        var owner = FindOwnerMonitor(layer) ?? covered.FirstOrDefault();
        return owner != null ? L10n.F("wp.screenTag", owner.Index) : L10n.T("wp.spanUnusedTag");
    }

    // ==================== LAYER STACK PANEL (TOP COVERS BOTTOM) ====================
    private void RebuildLayerList()
    {
        LayersListPanel.Children.Clear();

        if (_isLoadingCurrent && _layers.Count == 0)
        {
            LayersListPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("wp.loadingCurrent"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 22, 8, 22)
            });
            return;
        }

        if (_layers.Count == 0)
        {
            LayersListPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("wp.layersEmpty"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 22, 8, 22)
            });
            return;
        }

        // Render top-most layer first (index _layers.Count - 1 down to 0) so list order matches visual stacking
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            bool isSelected = ReferenceEquals(layer, _selectedLayer);
            bool canMoveUp = i < _layers.Count - 1;
            bool canMoveDown = i > 0;

            var rowCard = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 5, 5, 5),
                Margin = new Thickness(0, 0, 0, i == 0 ? 0 : 4),
                Cursor = Cursors.Hand
            };
            if (isSelected)
            {
                rowCard.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
                rowCard.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");
            }
            else
            {
                rowCard.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
                rowCard.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Thumbnail
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Info
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Action icons

            // Thumbnail preview
            var thumbHost = new Border
            {
                Width = 34,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                Background = ThemeService.FrozenBrush("#111622"),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var thumbClip = new RectangleGeometry(new Rect(0, 0, 34, 24), 4, 4);
            thumbClip.Freeze();
            thumbHost.Clip = thumbClip;
            var thumbImg = new Image
            {
                Source = layer.Image,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(thumbImg, BitmapScalingMode.Fant);
            thumbHost.Child = thumbImg;
            Grid.SetColumn(thumbHost, 0);
            grid.Children.Add(thumbHost);

            // Title + scope badge
            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var titleTb = new TextBlock
            {
                Text = GetLayerDisplayTitle(layer),
                FontSize = 11.2,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = string.IsNullOrWhiteSpace(layer.ImagePath) ? null : System.IO.Path.GetFileName(layer.ImagePath)
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            infoStack.Children.Add(titleTb);

            string scopeText = GetLayerScopeBadge(layer, out bool isMultiSpan);
            var subTb = new TextBlock
            {
                Text = scopeText,
                FontSize = 9.8,
                FontWeight = layer.AllowCrossScreen ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            };
            if (isMultiSpan)
                subTb.Foreground = ThemeService.FrozenBrush(ThemeService.IsDarkActive ? "#34D399" : "#059669");
            else if (layer.AllowCrossScreen)
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
            else
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            infoStack.Children.Add(subTb);
            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            // Compact vector actions: [Cross-Screen] [Up] [Down] [Delete]
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            // Cross-screen icon button (two bridged screen frames)
            var spanBtn = CreateLayerIconButton(
                "M 1,3.2 A 1,1 0 0 1 2,2.2 H 5.8 A 1,1 0 0 1 6.8,3.2 V 7.8 A 1,1 0 0 1 5.8,8.8 H 2 A 1,1 0 0 1 1,7.8 Z M 7.2,3.2 A 1,1 0 0 1 8.2,2.2 H 12 A 1,1 0 0 1 13,3.2 V 7.8 A 1,1 0 0 1 12,8.8 H 8.2 A 1,1 0 0 1 7.2,7.8 Z M 5.2,5.5 H 8.8",
                L10n.T("wp.crossScreenTip"),
                isActive: layer.AllowCrossScreen,
                enabled: true,
                danger: false,
                () => SetLayerCrossScreen(layer, !layer.AllowCrossScreen));
            actions.Children.Add(spanBtn);

            // Move Up (bring forward)
            var upBtn = CreateLayerIconButton(
                "M 2.5,7.8 L 6.5,3.5 L 10.5,7.8",
                L10n.T("wp.moveUpTip"),
                isActive: false,
                enabled: canMoveUp,
                danger: false,
                () => MoveLayerOrder(layer, +1));
            actions.Children.Add(upBtn);

            // Move Down (send backward)
            var downBtn = CreateLayerIconButton(
                "M 2.5,3.8 L 6.5,8.1 L 10.5,3.8",
                L10n.T("wp.moveDownTip"),
                isActive: false,
                enabled: canMoveDown,
                danger: false,
                () => MoveLayerOrder(layer, -1));
            actions.Children.Add(downBtn);

            // Delete layer
            var delBtn = CreateLayerIconButton(
                "M 3,3 L 9.5,9.5 M 9.5,3 L 3,9.5",
                L10n.T("wp.deleteLayerTip"),
                isActive: false,
                enabled: true,
                danger: true,
                () => RemoveLayer(layer));
            actions.Children.Add(delBtn);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            rowCard.Child = grid;
            rowCard.MouseLeftButtonDown += (_, ev) =>
            {
                CloseMonitorContextMenu();
                SelectLayer(layer, syncMonitor: true);
                ev.Handled = true;
            };

            LayersListPanel.Children.Add(rowCard);
        }
    }

    private Button CreateLayerIconButton(string pathData, string tooltip, bool isActive, bool enabled, bool danger, Action onClick)
    {
        var strokeBrush = !enabled
            ? (Brush)FindResource("TextMutedBrush")
            : isActive
                ? (Brush)FindResource("BrandBrush")
                : danger
                    ? ThemeService.FrozenBrush(ThemeService.IsDarkActive ? "#F87171" : "#DC2626")
                    : (Brush)FindResource("TextSecondaryBrush");

        var icon = new Path
        {
            Data = Geometry.Parse(pathData),
            Stroke = strokeBrush,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 11.5,
            Height = 11.5,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var btn = new Button
        {
            Style = (Style)FindResource("WinCtrlBtn"),
            Width = 21,
            Height = 21,
            Margin = new Thickness(1, 0, 0, 0),
            IsEnabled = enabled,
            Opacity = enabled ? 1.0 : 0.34,
            ToolTip = tooltip,
            Content = icon
        };
        if (isActive)
            btn.SetResourceReference(Button.BackgroundProperty, "BrandSoftBrush");

        btn.PreviewMouseLeftButtonDown += (_, ev) => ev.Handled = false;
        btn.Click += (_, ev) =>
        {
            ev.Handled = true;
            CloseMonitorContextMenu();
            onClick();
        };
        return btn;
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
            Activate();
        }
        else
        {
            if (_liveOverlays.Remove(mon.GdiName, out var overlay))
            {
                try { overlay.Close(); } catch { }
            }
        }

        UpdateInspectorState(rebuildLayers: false);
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

    // ==================== STAGE RENDERING (PROPORTIONAL MONITORS + CROSS-SCREEN + Z-ORDER + HANDLES + GUIDES) ====================
    private void RedrawStage()
    {
        UpdateStageProjection();
        StageCanvas.Children.Clear();

        if (_monitors.Count == 0) return;

        // 1. Background dim overflow rendering of all image layers (in Z-order so cropped edges remain visible & easy to grab)
        foreach (var layer in _layers)
        {
            var r = DeskToCanvas(layer.Bounds);
            var ghost = new Image
            {
                Source = layer.Image,
                Width = Math.Max(1, r.Width),
                Height = Math.Max(1, r.Height),
                Stretch = Stretch.Fill,
                Opacity = ReferenceEquals(layer, _selectedLayer) ? 0.34 : 0.14,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(ghost, BitmapScalingMode.Fant);
            Canvas.SetLeft(ghost, r.Left);
            Canvas.SetTop(ghost, r.Top);
            StageCanvas.Children.Add(ghost);
        }

        // 2. Render each active monitor cutout with crisp 100%-opacity clipped image layers in Z-order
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
                Cursor = FindTopLayerForMonitor(mon) != null ? Cursors.SizeAll : Cursors.Hand
            };
            var clipGeo = new RectangleGeometry(new Rect(0, 0, monHost.Width, monHost.Height), 5, 5);
            clipGeo.Freeze();
            monHost.Clip = clipGeo;

            // Clipped crisp image canvas inside this monitor (respects AllowCrossScreen and layer Z-order)
            var monImgCanvas = new Canvas { Width = monHost.Width, Height = monHost.Height, IsHitTestVisible = false };
            bool monHasImg = false;
            foreach (var layer in _layers)
            {
                if (!WallpaperService.LayerAppliesToMonitor(layer, mon)) continue;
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
                var canvasPt = ev.GetPosition(StageCanvas);
                var deskPt = CanvasToDesk(canvasPt);
                var hitLayer = HitTestTopLayerAt(deskPt, monCopy) ?? FindTopLayerForMonitor(monCopy);
                if (hitLayer != null)
                {
                    _selectedLayer = hitLayer;
                    StartMoveDrag(canvasPt);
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
                var canvasPt = ev.GetPosition(StageCanvas);
                var deskPt = CanvasToDesk(canvasPt);
                var hitLayer = HitTestTopLayerAt(deskPt, monCopy) ?? FindTopLayerForMonitor(monCopy);
                if (hitLayer != null) _selectedLayer = hitLayer;
                UpdateInspectorState();
                RedrawStage();
                OpenMonitorContextMenu(monCopy, hitLayer, canvasPt);
                ev.Handled = true;
            };

            Canvas.SetLeft(monHost, mr.Left);
            Canvas.SetTop(monHost, mr.Top);
            StageCanvas.Children.Add(monHost);

            Canvas.SetLeft(frameBorder, mr.Left);
            Canvas.SetTop(frameBorder, mr.Top);
            StageCanvas.Children.Add(frameBorder);
        }

        // 3. Selected layer outline + 4 corner resize handles (always on top for reliable grabbing)
        if (_selectedLayer != null)
        {
            var sr = DeskToCanvas(_selectedLayer.Bounds);

            var accentHex = _selectedLayer.AllowCrossScreen ? "#10B981" : "#434AF9";
            var dragBox = new Border
            {
                Width = Math.Max(12, sr.Width),
                Height = Math.Max(12, sr.Height),
                Background = Brushes.Transparent,
                BorderBrush = ThemeService.FrozenBrush(accentHex),
                BorderThickness = new Thickness(1.6),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dragBox, sr.Left);
            Canvas.SetTop(dragBox, sr.Top);
            StageCanvas.Children.Add(dragBox);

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

            AddCornerHandle("TL", sr.Left, sr.Top, Cursors.SizeNWSE, accentHex);
            AddCornerHandle("TR", sr.Right, sr.Top, Cursors.SizeNESW, accentHex);
            AddCornerHandle("BL", sr.Left, sr.Bottom, Cursors.SizeNESW, accentHex);
            AddCornerHandle("BR", sr.Right, sr.Bottom, Cursors.SizeNWSE, accentHex);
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

    private void AddCornerHandle(string cornerTag, double cx, double cy, Cursor cursor, string accentHex)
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
                BorderBrush = ThemeService.FrozenBrush(accentHex),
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

        CancelReload();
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
            if (Math.Abs(dxDesk) > 1 || Math.Abs(dyDesk) > 1)
                _selectedLayer.IsSystemCurrent = false;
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
            _selectedLayer.IsSystemCurrent = false;
            _activeGuideX = res.GuideX;
            _activeGuideY = res.GuideY;
        }

        UpdateInspectorState(rebuildLayers: false);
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
        UpdateInspectorState(rebuildLayers: true);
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
        _selectedLayer.IsSystemCurrent = false;
        UpdateInspectorState(rebuildLayers: true);
        RedrawStage();
        SyncAllLiveOverlays();
        e.Handled = true;
    }

    // ==================== EXTERNAL DRAG-AND-DROP ONTO MONITOR ====================
    private static List<string> ExtractDroppedImagePaths(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return new();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return new();
        return files.Where(WallpaperService.IsSupportedImageFile).ToList();
    }

    private void Stage_DragOver(object sender, DragEventArgs e)
    {
        var paths = ExtractDroppedImagePaths(e);
        if (paths.Count == 0)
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

    private async void Stage_Drop(object sender, DragEventArgs e)
    {
        _dropHighlightGdi = null;
        e.Handled = true;
        var paths = ExtractDroppedImagePaths(e);
        if (paths.Count == 0)
        {
            RedrawStage();
            return;
        }

        var mon = HitTestMonitorAtCanvas(e.GetPosition(StageCanvas)) ?? _selectedMonitor ?? _monitors.FirstOrDefault();
        if (mon != null)
        {
            for (int i = 0; i < paths.Count; i++)
                await LoadImageOntoMonitor(paths[i], mon, i == 0 ? AddImageMode.Smart : AddImageMode.NewLayer);
        }
        else
        {
            RedrawStage();
        }
        e.Handled = true;
    }

    // ==================== RIGHT-CLICK CONTEXT MENU FOR MONITOR & LAYER ====================
    private void CloseMonitorContextMenu()
    {
        if (_monitorContextPopup != null)
        {
            _monitorContextPopup.IsOpen = false;
            _monitorContextPopup = null;
        }
    }

    private void OpenMonitorContextMenu(WallpaperMonitorInfo mon, WallpaperLayer? hitLayer, Point stagePos)
    {
        CloseMonitorContextMenu();

        var menuList = new StackPanel();

        Button MakeMenuItem(string text, Action onClick, bool danger = false, bool enabled = true)
        {
            var b = new Button
            {
                Style = (Style)FindResource(danger ? "CardPopupDangerItemBtn" : "CardPopupMenuItemBtn"),
                IsEnabled = enabled,
                Opacity = enabled ? 1.0 : 0.42,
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

        Border MakeDivider()
        {
            var div = new Border { Height = 1, Margin = new Thickness(4, 3, 4, 3) };
            div.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            return div;
        }

        menuList.Children.Add(MakeMenuItem(L10n.T("wp.replaceImg"), () => BrowseImageForMonitor(mon, AddImageMode.ReplaceMonitor)));
        menuList.Children.Add(MakeMenuItem(L10n.T("wp.addLayerMenu"), () => BrowseImageForMonitor(mon, AddImageMode.NewLayer)));

        if (hitLayer != null)
        {
            menuList.Children.Add(MakeDivider());
            menuList.Children.Add(MakeMenuItem(
                hitLayer.AllowCrossScreen ? L10n.T("wp.singleScreenMenu") : L10n.T("wp.crossScreenMenu"),
                () => SetLayerCrossScreen(hitLayer, !hitLayer.AllowCrossScreen)));
            menuList.Children.Add(MakeMenuItem(L10n.T("wp.fitCover"), () => { _selectedMonitor = mon; _selectedLayer = hitLayer; FitSelectedLayer(true); }));
            menuList.Children.Add(MakeMenuItem(L10n.T("wp.fitContain"), () => { _selectedMonitor = mon; _selectedLayer = hitLayer; FitSelectedLayer(false); }));

            if (_layers.Count > 1)
            {
                int idx = _layers.IndexOf(hitLayer);
                menuList.Children.Add(MakeDivider());
                menuList.Children.Add(MakeMenuItem(L10n.T("wp.moveTopMenu"), () => MoveLayerToEdge(hitLayer, toTop: true), enabled: idx < _layers.Count - 1));
                menuList.Children.Add(MakeMenuItem(L10n.T("wp.moveUpMenu"), () => MoveLayerOrder(hitLayer, +1), enabled: idx < _layers.Count - 1));
                menuList.Children.Add(MakeMenuItem(L10n.T("wp.moveDownMenu"), () => MoveLayerOrder(hitLayer, -1), enabled: idx > 0));
                menuList.Children.Add(MakeMenuItem(L10n.T("wp.moveBottomMenu"), () => MoveLayerToEdge(hitLayer, toTop: false), enabled: idx > 0));
            }

            menuList.Children.Add(MakeDivider());
            menuList.Children.Add(MakeMenuItem(L10n.T("wp.clearMon"), () => RemoveLayer(hitLayer), danger: true));
        }

        var trans = new TranslateTransform(0, -4);
        var card = new Border
        {
            MinWidth = 176,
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
        if (mon != null) BrowseImageForMonitor(mon, AddImageMode.Smart);
    }

    private void AddLayerBtn_Click(object sender, RoutedEventArgs e)
    {
        var mon = _selectedMonitor ?? _monitors.FirstOrDefault();
        if (mon != null) BrowseImageForMonitor(mon, AddImageMode.NewLayer);
    }

    private void FitCover_Click(object sender, RoutedEventArgs e) => FitSelectedLayer(true);
    private void FitContain_Click(object sender, RoutedEventArgs e) => FitSelectedLayer(false);

    private void ReloadCurrent_Click(object sender, RoutedEventArgs e)
    {
        _ = LoadCurrentWallpapersAsync(onlyIfEmpty: false);
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        CancelReload();
        _layers.Clear();
        _selectedLayer = null;
        ComputeDesktopBounds();
        UpdateInspectorState();
        RedrawStage();
        SyncAllLiveOverlays();
    }

    private void CrossScreenCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressCrossCheck || _selectedLayer == null) return;
        SetLayerCrossScreen(_selectedLayer, CrossScreenCheckBox.IsChecked == true);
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

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_layers.Count == 0 || _applying) return;
        CancelReload();
        _applying = true;
        IsEnabled = false;
        try
        {
            var result = await WallpaperService.ApplyAsync(_monitors, _layers);
            AppliedMonitorCount = result.Applied;
            if (result.Issues.Count > 0)
            {
                AppDialog.Alert(this, L10n.T("dlg.errorTitle"),
                    L10n.F("wp.applyError", string.Join(Environment.NewLine, result.Issues)), AppDialogKind.Warning);
                return;
            }
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), L10n.F("wp.applyError", ex.Message), AppDialogKind.Error);
            return;
        }
        finally { _applying = false; IsEnabled = true; }
        CloseAllLiveOverlays();
        CloseWithAnimation(true);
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
