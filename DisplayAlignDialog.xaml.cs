using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class DisplayAlignDialog : Window
{
    private const double StagePadding = 40.0;

    private List<WallpaperMonitorInfo> _monitors = new();
    private readonly List<SavedPath> _originalPaths;
    private readonly Dictionary<string, DisplayRulerOverlay> _rulerOverlays = new(StringComparer.OrdinalIgnoreCase);

    private WallpaperMonitorInfo? _targetMonitor;
    private WallpaperMonitorInfo? _refMonitor;
    private AlignAxis _axis = AlignAxis.Vertical;
    private double? _parsedTick;
    private (int Left, int Top)? _previewTargetPos;

    private bool _suppressUiEvents;
    private bool _hasAppliedChanges;
    private bool _isClosing;
    private bool _applying;
    private Popup? _monitorMenuPopup;

    public bool DidApplyAnyChange => _hasAppliedChanges;

    public DisplayAlignDialog()
    {
        InitializeComponent();

        try { _originalPaths = DisplayEngine.CaptureCurrentLayout(); }
        catch { _originalPaths = new(); }

        TitleText.Text = L10n.T("align.title");
        SubtitleText.Text = L10n.T("align.sub");
        ShowRulersText.Text = L10n.T("align.showRulers");
        TargetLabelText.Text = L10n.T("align.targetLabel");
        RefLabelText.Text = L10n.T("align.refLabel");
        AxisLabelText.Text = L10n.T("align.axisLabel");
        TickHintText.Text = L10n.T("align.tickHint");
        SingleMonitorNotice.Text = L10n.T("align.needTwo");
        ResetBtn.Content = L10n.T("align.reset");
        CloseBtn.Content = L10n.T("wp.close");
        ApplyBtn.Content = L10n.T("align.apply");

        ReloadMonitors(preserveSelection: false);

        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateDialogOpen(DialogCard, DialogScale);
            RedrawStage();
            if (ShowRulersCheckBox.IsChecked == true)
                SyncRulerOverlays(show: true);
        };

        Closing += (_, e) => e.Cancel = _applying;
        Closed += (_, _) => CloseAllRulerOverlays();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseWithAnimation();
            }
        };
    }

    private static string FormatMonitorLabel(WallpaperMonitorInfo m) =>
        $"{(m.IsPrimary ? "★ " : "")}{m.Index} · {m.FriendlyName} ({m.Width}×{m.Height})";

    private void ReloadMonitors(bool preserveSelection)
    {
        string? prevTargetGdi = preserveSelection ? _targetMonitor?.GdiName : null;
        string? prevRefGdi = preserveSelection ? _refMonitor?.GdiName : null;

        _monitors = WallpaperService.GetActiveMonitors();
        bool multi = _monitors.Count >= 2;

        SingleMonitorNotice.Visibility = multi ? Visibility.Collapsed : Visibility.Visible;
        CalibrationForm.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        ApplyBtn.IsEnabled = multi;
        ResetBtn.IsEnabled = _hasAppliedChanges && _originalPaths.Count > 0;

        if (!multi)
        {
            _targetMonitor = _monitors.FirstOrDefault();
            _refMonitor = null;
            RedrawStage();
            return;
        }

        _refMonitor = (prevRefGdi != null ? _monitors.FirstOrDefault(m => m.GdiName == prevRefGdi) : null)
                      ?? _monitors.FirstOrDefault(m => m.IsPrimary)
                      ?? _monitors[0];

        _targetMonitor = (prevTargetGdi != null ? _monitors.FirstOrDefault(m => m.GdiName == prevTargetGdi && m != _refMonitor) : null)
                         ?? _monitors.FirstOrDefault(m => m != _refMonitor && m.Height > m.Width)
                         ?? _monitors.FirstOrDefault(m => m != _refMonitor);

        _suppressUiEvents = true;
        var labels = _monitors.Select(FormatMonitorLabel).ToList();
        TargetCombo.ItemsSource = labels;
        RefCombo.ItemsSource = labels;
        TargetCombo.SelectedIndex = _targetMonitor != null ? _monitors.IndexOf(_targetMonitor) : 0;
        RefCombo.SelectedIndex = _refMonitor != null ? _monitors.IndexOf(_refMonitor) : 0;

        AxisCombo.ItemsSource = new[]
        {
            L10n.T("align.axisVertical"),
            L10n.T("align.axisHorizontal")
        };

        if (_refMonitor != null && _targetMonitor != null)
        {
            _axis = DisplayAlignService.DetectPreferredAxis(_refMonitor.Bounds, _targetMonitor.Bounds);
            AxisCombo.SelectedIndex = _axis == AlignAxis.Vertical ? 0 : 1;
        }
        _suppressUiEvents = false;

        RefreshPromptAndCurrentTick(fillInputBox: true);
        RedrawStage();
        if (ShowRulersCheckBox.IsChecked == true && IsLoaded)
            SyncRulerOverlays(show: true);
    }

    private void RefreshPromptAndCurrentTick(bool fillInputBox)
    {
        if (_refMonitor == null || _targetMonitor == null || _refMonitor == _targetMonitor)
        {
            _previewTargetPos = null;
            ApplyBtn.IsEnabled = false;
            return;
        }

        string refName = $"{_refMonitor.Index} · {_refMonitor.FriendlyName}";
        string tgtName = $"{_targetMonitor.Index} · {_targetMonitor.FriendlyName}";
        TickPromptText.Text = _axis == AlignAxis.Vertical
            ? L10n.F("align.tickPromptVert", refName, tgtName)
            : L10n.F("align.tickPromptHoriz", refName, tgtName);

        if (fillInputBox)
        {
            double curTick = DisplayAlignService.ComputeCurrentTickAtReferenceZero(_refMonitor.Bounds, _targetMonitor.Bounds, _axis);
            _suppressUiEvents = true;
            TickInputBox.Text = curTick.ToString("0.#", CultureInfo.InvariantCulture);
            _suppressUiEvents = false;
        }

        RecalculatePreview();
    }

    private void RecalculatePreview()
    {
        if (_refMonitor == null || _targetMonitor == null || _refMonitor == _targetMonitor)
        {
            _parsedTick = null;
            _previewTargetPos = null;
            ApplyBtn.IsEnabled = false;
            return;
        }

        string raw = (TickInputBox.Text ?? "").Trim().Replace('＋', '+').Replace('－', '-');
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
            && double.IsFinite(val)
            && val >= DisplayAlignService.MinTick
            && val <= DisplayAlignService.MaxTick)
        {
            _parsedTick = val;
            var pos = DisplayAlignService.ComputeAlignedPosition(_refMonitor.Bounds, _targetMonitor.Bounds, _axis, val);
            _previewTargetPos = pos;
            int delta = _axis == AlignAxis.Vertical ? (pos.NewTop - _targetMonitor.Top) : (pos.NewLeft - _targetMonitor.Left);
            string sign = delta >= 0 ? "+" : "";
            PreviewDeltaText.Text = L10n.F("align.previewDelta",
                _targetMonitor.Left, _targetMonitor.Top, pos.NewLeft, pos.NewTop, sign, delta);
            ApplyBtn.IsEnabled = true;
        }
        else
        {
            _parsedTick = null;
            _previewTargetPos = null;
            PreviewDeltaText.Text = L10n.T("align.invalidTick");
            ApplyBtn.IsEnabled = false;
        }

        RedrawStage();
    }

    // ==================== 4-EDGE CURVED-ARC RULER OVERLAYS ====================
    private void SyncRulerOverlays(bool show)
    {
        if (!show)
        {
            CloseAllRulerOverlays();
            return;
        }

        var activeGdis = new HashSet<string>(_monitors.Select(m => m.GdiName), StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _rulerOverlays.Keys.Where(k => !activeGdis.Contains(k)).ToList())
        {
            try { _rulerOverlays[stale].Close(); } catch { }
            _rulerOverlays.Remove(stale);
        }

        foreach (var mon in _monitors)
        {
            bool isRef = _refMonitor != null && string.Equals(mon.GdiName, _refMonitor.GdiName, StringComparison.OrdinalIgnoreCase);
            bool isTgt = _targetMonitor != null && string.Equals(mon.GdiName, _targetMonitor.GdiName, StringComparison.OrdinalIgnoreCase);

            if (_rulerOverlays.TryGetValue(mon.GdiName, out var existing))
            {
                existing.UpdateRoleAndMonitor(mon, isRef, isTgt);
            }
            else
            {
                var overlay = new DisplayRulerOverlay(mon, this, isRef, isTgt);
                overlay.PrecisionModeChanged += OnOverlayPrecisionModeChanged;
                overlay.PrecisionTickCommitted += OnOverlayPrecisionTickCommitted;
                _rulerOverlays[mon.GdiName] = overlay;
                overlay.Show();
            }
        }

        Activate();
    }

    private void OnOverlayPrecisionModeChanged(DisplayRulerOverlay sourceOverlay, AlignAxis axis, bool active)
    {
        if (active)
        {
            if (_refMonitor != null &&
                !string.Equals(sourceOverlay.Monitor.GdiName, _refMonitor.GdiName, StringComparison.OrdinalIgnoreCase) &&
                _rulerOverlays.TryGetValue(_refMonitor.GdiName, out var refOverlay))
            {
                refOverlay.SetReferenceZeroBeam(true, axis);
            }
        }
        else
        {
            foreach (var ov in _rulerOverlays.Values)
                ov.SetReferenceZeroBeam(false, axis);
        }
    }

    private void OnOverlayPrecisionTickCommitted(DisplayRulerOverlay sourceOverlay, AlignAxis axis, double exactTick)
    {
        if (_refMonitor == null) return;
        if (string.Equals(sourceOverlay.Monitor.GdiName, _refMonitor.GdiName, StringComparison.OrdinalIgnoreCase))
            return;

        var matchedTarget = _monitors.FirstOrDefault(m =>
            string.Equals(m.GdiName, sourceOverlay.Monitor.GdiName, StringComparison.OrdinalIgnoreCase));
        if (matchedTarget == null) return;

        bool targetChanged = !ReferenceEquals(_targetMonitor, matchedTarget);
        _targetMonitor = matchedTarget;
        _axis = axis;

        _suppressUiEvents = true;
        TargetCombo.SelectedIndex = _monitors.IndexOf(matchedTarget);
        AxisCombo.SelectedIndex = axis == AlignAxis.Vertical ? 0 : 1;
        TickInputBox.Text = exactTick.ToString("0.0", CultureInfo.InvariantCulture);
        _suppressUiEvents = false;

        RefreshPromptAndCurrentTick(fillInputBox: false);
        if (targetChanged && ShowRulersCheckBox.IsChecked == true)
            SyncRulerOverlays(show: true);

        // Gently focus the dialog & highlight the filled tick box so user can immediately click Apply
        Activate();
        TickInputBox.Focus();
        TickInputBox.SelectAll();
    }

    private void CloseAllRulerOverlays()
    {
        foreach (var overlay in _rulerOverlays.Values.ToList())
        {
            overlay.PrecisionModeChanged -= OnOverlayPrecisionModeChanged;
            overlay.PrecisionTickCommitted -= OnOverlayPrecisionTickCommitted;
            try { overlay.Close(); } catch { }
        }
        _rulerOverlays.Clear();
    }

    // ==================== MULTI-MONITOR THUMBNAIL STAGE ====================
    private void RedrawStage()
    {
        StageCanvas.Children.Clear();
        if (_monitors.Count == 0) return;

        double w = StageCanvas.ActualWidth > 40 ? StageCanvas.ActualWidth : 540;
        double h = StageCanvas.ActualHeight > 40 ? StageCanvas.ActualHeight : 420;

        // Compute bounding box covering both current monitors AND previewed new position of target monitor
        double minX = _monitors.Min(m => (double)m.Left);
        double minY = _monitors.Min(m => (double)m.Top);
        double maxX = _monitors.Max(m => (double)m.Right);
        double maxY = _monitors.Max(m => (double)m.Bottom);

        if (_targetMonitor != null && _previewTargetPos.HasValue)
        {
            var p = _previewTargetPos.Value;
            minX = Math.Min(minX, p.Left);
            minY = Math.Min(minY, p.Top);
            maxX = Math.Max(maxX, p.Left + _targetMonitor.Width);
            maxY = Math.Max(maxY, p.Top + _targetMonitor.Height);
        }

        double deskW = Math.Max(1, maxX - minX);
        double deskH = Math.Max(1, maxY - minY);
        double availW = Math.Max(60, w - StagePadding * 2);
        double availH = Math.Max(60, h - StagePadding * 2);
        double scale = Math.Min(availW / deskW, availH / deskH);
        double ox = StagePadding + (availW - deskW * scale) / 2.0;
        double oy = StagePadding + (availH - deskH * scale) / 2.0;

        Rect ToCanvas(double x, double y, double rw, double rh) =>
            new(ox + (x - minX) * scale, oy + (y - minY) * scale, rw * scale, rh * scale);

        // Draw each monitor thumbnail
        foreach (var mon in _monitors)
        {
            var monCopy = mon;
            bool isRef = ReferenceEquals(mon, _refMonitor);
            bool isTgt = ReferenceEquals(mon, _targetMonitor);

            bool hasShift = isTgt && _previewTargetPos.HasValue &&
                            (_previewTargetPos.Value.Left != mon.Left || _previewTargetPos.Value.Top != mon.Top);

            // If target monitor has a live preview shift, render a dashed ghost at its original position first
            if (hasShift)
            {
                var origR = ToCanvas(mon.Left, mon.Top, mon.Width, mon.Height);
                var ghost = new Rectangle
                {
                    Width = origR.Width,
                    Height = origR.Height,
                    RadiusX = 6,
                    RadiusY = 6,
                    Fill = ThemeService.FrozenBrush("#1864748B"),
                    Stroke = ThemeService.FrozenBrush("#8894A3B8"),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(ghost, origR.Left);
                Canvas.SetTop(ghost, origR.Top);
                StageCanvas.Children.Add(ghost);
            }

            double drawX = hasShift ? _previewTargetPos!.Value.Left : mon.Left;
            double drawY = hasShift ? _previewTargetPos!.Value.Top : mon.Top;
            var r = ToCanvas(drawX, drawY, mon.Width, mon.Height);

            var accent = isRef ? ThemeService.FrozenBrush("#10B981")
                       : isTgt ? ThemeService.FrozenBrush("#434AF9")
                       : (Brush)FindResource("TileBorderBrush");

            var tile = new Border
            {
                Width = Math.Max(24, r.Width),
                Height = Math.Max(24, r.Height),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(isRef || isTgt ? 2.2 : 1.2),
                BorderBrush = accent,
                Cursor = Cursors.Hand
            };
            tile.SetResourceReference(Border.BackgroundProperty, isTgt ? "BrandSoftBrush" : "TileBgBrush");

            var tileGrid = new Grid();

            // Subtle mini center tick markers along all 4 edges of the thumbnail
            AddMiniEdgeTick(tileGrid, HorizontalAlignment.Left, VerticalAlignment.Center, 7, 2, accent);
            AddMiniEdgeTick(tileGrid, HorizontalAlignment.Right, VerticalAlignment.Center, 7, 2, accent);
            AddMiniEdgeTick(tileGrid, HorizontalAlignment.Center, VerticalAlignment.Top, 2, 7, accent);
            AddMiniEdgeTick(tileGrid, HorizontalAlignment.Center, VerticalAlignment.Bottom, 2, 7, accent);

            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            centerStack.Children.Add(new TextBlock
            {
                Text = (mon.IsPrimary ? "★ " : "") + mon.Index,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = isRef || isTgt ? accent : (Brush)FindResource("TextPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            centerStack.Children.Add(new TextBlock
            {
                Text = $"{mon.Width}×{mon.Height}",
                FontSize = 9.5,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 0)
            });
            if (isRef || isTgt)
            {
                centerStack.Children.Add(new TextBlock
                {
                    Text = isRef
                        ? (L10n.IsEnglish ? "Reference (0)" : "基准屏 (0)")
                        : (L10n.IsEnglish ? "Target" : "待调整"),
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            tileGrid.Children.Add(centerStack);
            tile.Child = tileGrid;

            tile.MouseLeftButtonDown += (_, ev) =>
            {
                CloseMonitorContextMenu();
                if (_monitors.Count >= 2 && monCopy != _refMonitor)
                {
                    SelectTargetAndReference(monCopy, _refMonitor!);
                }
                ev.Handled = true;
            };

            tile.MouseRightButtonUp += (_, ev) =>
            {
                OpenMonitorContextMenu(monCopy, ev.GetPosition(StageCanvas));
                ev.Handled = true;
            };

            Canvas.SetLeft(tile, r.Left);
            Canvas.SetTop(tile, r.Top);
            StageCanvas.Children.Add(tile);
        }

        // Draw crisp emerald reference zero alignment line extending from Reference center across the stage
        if (_refMonitor != null && _targetMonitor != null)
        {
            var refR = ToCanvas(_refMonitor.Left, _refMonitor.Top, _refMonitor.Width, _refMonitor.Height);
            if (_axis == AlignAxis.Vertical)
            {
                double cy = refR.Top + refR.Height * 0.5;
                StageCanvas.Children.Add(new Line
                {
                    X1 = 10, Y1 = cy, X2 = w - 10, Y2 = cy,
                    Stroke = ThemeService.FrozenBrush("#9910B981"),
                    StrokeThickness = 1.25,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                });
            }
            else
            {
                double cx = refR.Left + refR.Width * 0.5;
                StageCanvas.Children.Add(new Line
                {
                    X1 = cx, Y1 = 10, X2 = cx, Y2 = h - 10,
                    Stroke = ThemeService.FrozenBrush("#9910B981"),
                    StrokeThickness = 1.25,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                });
            }
        }
    }

    private static void AddMiniEdgeTick(Grid host, HorizontalAlignment ha, VerticalAlignment va, double w, double h, Brush brush)
    {
        host.Children.Add(new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(1),
            Background = brush,
            Opacity = 0.72,
            HorizontalAlignment = ha,
            VerticalAlignment = va,
            IsHitTestVisible = false
        });
    }

    // ==================== RIGHT-CLICK CONTEXT MENU ====================
    private void SelectTargetAndReference(WallpaperMonitorInfo target, WallpaperMonitorInfo reference)
    {
        _targetMonitor = target;
        _refMonitor = reference;
        _axis = DisplayAlignService.DetectPreferredAxis(reference.Bounds, target.Bounds);

        _suppressUiEvents = true;
        TargetCombo.SelectedIndex = _monitors.IndexOf(target);
        RefCombo.SelectedIndex = _monitors.IndexOf(reference);
        AxisCombo.SelectedIndex = _axis == AlignAxis.Vertical ? 0 : 1;
        _suppressUiEvents = false;

        RefreshPromptAndCurrentTick(fillInputBox: true);
        if (ShowRulersCheckBox.IsChecked == true)
            SyncRulerOverlays(show: true);

        TickInputBox.Focus();
        TickInputBox.SelectAll();
    }

    private void CloseMonitorContextMenu()
    {
        if (_monitorMenuPopup != null)
        {
            _monitorMenuPopup.IsOpen = false;
            _monitorMenuPopup = null;
        }
    }

    private void OpenMonitorContextMenu(WallpaperMonitorInfo clickedMon, Point stagePos)
    {
        CloseMonitorContextMenu();
        var others = _monitors.Where(m => m != clickedMon)
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Index)
            .ToList();
        if (others.Count == 0) return;

        var menuList = new StackPanel();
        foreach (var refCandidate in others)
        {
            var refCopy = refCandidate;
            string label = refCandidate.IsPrimary
                ? L10n.F("align.menuAlignToPrimary", $"{refCandidate.Index} · {refCandidate.FriendlyName}")
                : L10n.F("align.menuAlignToOther", $"{refCandidate.Index} · {refCandidate.FriendlyName}");

            var btn = new Button
            {
                Style = (Style)FindResource("CardPopupMenuItemBtn"),
                Content = new TextBlock
                {
                    Text = label,
                    FontSize = 12.5,
                    FontWeight = refCandidate.IsPrimary ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = (Brush)FindResource("TextPrimaryBrush")
                }
            };
            btn.Click += (_, _) =>
            {
                CloseMonitorContextMenu();
                SelectTargetAndReference(clickedMon, refCopy);
            };
            menuList.Children.Add(btn);
        }

        var trans = new TranslateTransform(0, -4);
        var card = new Border
        {
            MinWidth = 196,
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
            if (ReferenceEquals(_monitorMenuPopup, popup))
                _monitorMenuPopup = null;
        };

        _monitorMenuPopup = popup;
        popup.IsOpen = true;

        var dur = TimeSpan.FromMilliseconds(130);
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = AnimationHelper.EaseOut });
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, 0, dur) { EasingFunction = AnimationHelper.EaseOut });
    }

    // ==================== EVENT HANDLERS ====================
    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawStage();

    private void ShowRulers_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncRulerOverlays(ShowRulersCheckBox.IsChecked == true);
    }

    private void TargetOrRefCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _monitors.Count < 2) return;
        int tIdx = TargetCombo.SelectedIndex;
        int rIdx = RefCombo.SelectedIndex;
        if (tIdx < 0 || tIdx >= _monitors.Count || rIdx < 0 || rIdx >= _monitors.Count) return;

        // If user picks the same display for both, automatically swap the other one
        if (tIdx == rIdx)
        {
            int fallback = (tIdx + 1) % _monitors.Count;
            _suppressUiEvents = true;
            if (ReferenceEquals(sender, TargetCombo))
            {
                rIdx = fallback;
                RefCombo.SelectedIndex = rIdx;
            }
            else
            {
                tIdx = fallback;
                TargetCombo.SelectedIndex = tIdx;
            }
            _suppressUiEvents = false;
        }

        _targetMonitor = _monitors[tIdx];
        _refMonitor = _monitors[rIdx];
        _axis = DisplayAlignService.DetectPreferredAxis(_refMonitor.Bounds, _targetMonitor.Bounds);
        _suppressUiEvents = true;
        AxisCombo.SelectedIndex = _axis == AlignAxis.Vertical ? 0 : 1;
        _suppressUiEvents = false;

        RefreshPromptAndCurrentTick(fillInputBox: true);
        if (ShowRulersCheckBox.IsChecked == true)
            SyncRulerOverlays(show: true);
    }

    private void AxisCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _axis = AxisCombo.SelectedIndex == 1 ? AlignAxis.Horizontal : AlignAxis.Vertical;
        RefreshPromptAndCurrentTick(fillInputBox: true);
    }

    private void TickInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        RecalculatePreview();
    }

    private void TickInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ApplyBtn.IsEnabled)
        {
            e.Handled = true;
            Apply_Click(sender, e);
        }
    }

    private void NudgeTick(double delta)
    {
        double cur = _parsedTick ?? 0;
        double next = Math.Round(Math.Clamp(cur + delta, DisplayAlignService.MinTick, DisplayAlignService.MaxTick), 1);
        TickInputBox.Text = next.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private void NudgeMinus_Click(object sender, RoutedEventArgs e) => NudgeTick(-1.0);
    private void NudgePlus_Click(object sender, RoutedEventArgs e) => NudgeTick(1.0);

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_targetMonitor != null && _previewTargetPos is { } pos)
            ChangePosition(_targetMonitor, pos.Left, pos.Top);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_originalPaths.Count > 0) ChangePosition(null, 0, 0);
    }

    private async void ChangePosition(WallpaperMonitorInfo? target, int left, int top)
    {
        if (_applying || _isClosing) return;
        _applying = true;
        IsEnabled = false;
        var preview = _monitors.ToArray();
        try
        {
            await System.Threading.Tasks.Task.Run(() =>
                DisplayAlignService.ApplyChecked(preview, _originalPaths, target, left, top));
            _hasAppliedChanges = true;
            PreviewDeltaText.Text = target == null ? L10n.T("align.resetToast") :
                L10n.F("align.appliedToast", $"{target.Index} · {target.FriendlyName}");
        }
        catch (Exception ex)
        {
            if (ex is DisplayEngine.PartialDisplayException) _hasAppliedChanges = true;
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), L10n.F("align.applyError", ex.Message), AppDialogKind.Error);
        }
        finally
        {
            IsEnabled = true;
            _applying = false;
            ReloadMonitors(preserveSelection: true);
        }
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseWithAnimation();

    private void CloseWithAnimation()
    {
        if (_isClosing) return;
        _isClosing = true;
        CloseMonitorContextMenu();
        CloseAllRulerOverlays();
        AnimationHelper.AnimateDialogClose(DialogCard, DialogScale, () =>
        {
            DialogResult = _hasAppliedChanges;
            Close();
        });
    }
}
