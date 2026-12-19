using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class DisplayRulerOverlay : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int VK_LBUTTON = 0x01;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const double EndThickness = 34.0;
    private const double PeakThickness = 52.0;
    private const double NormalTickHighlightLen = 16.0;
    private const double PrecisionBeamLen = 196.0;
    private const int LongPressHoldMs = 220;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private enum RulerEdge { None, Left, Right, Top, Bottom }

    public WallpaperMonitorInfo Monitor { get; private set; }
    private readonly Window _hostDialog;
    private readonly DispatcherTimer _cursorTimer;
    private readonly DispatcherTimer _longPressTimer;
    private bool _isReference;
    private bool _isTarget;

    private bool _bubbleVisible;
    private RulerEdge _activeEdge = RulerEdge.None;
    private double _activeTick = double.NaN;
    private int _bubbleAnimGen;
    private double _lastCanvasW;
    private double _lastCanvasH;
    private double _lastClearance;

    // Long-press precision alignment state
    private bool _isMouseHeldOnRuler;
    private bool _isPrecisionMode;
    private RulerEdge _precisionEdge = RulerEdge.None;
    private double _precisionTick;
    private double _currentTickLineLen = NormalTickHighlightLen;
    private int _refBeamAnimGen;

    public event Action<DisplayRulerOverlay, AlignAxis, bool>? PrecisionModeChanged;
    public event Action<DisplayRulerOverlay, AlignAxis, double>? PrecisionTickCommitted;

    public DisplayRulerOverlay(WallpaperMonitorInfo monitor, Window hostDialog, bool isReference = false, bool isTarget = false)
    {
        InitializeComponent();
        Monitor = monitor;
        _hostDialog = hostDialog;
        _isReference = isReference;
        _isTarget = isTarget;

        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _cursorTimer.Tick += (_, _) => PollCursorHover();

        _longPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(LongPressHoldMs) };
        _longPressTimer.Tick += (_, _) =>
        {
            _longPressTimer.Stop();
            if (_isMouseHeldOnRuler && !_isPrecisionMode && _activeEdge != RulerEdge.None)
                EnterPrecisionMode(_activeEdge);
        };

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // Transparent background pixels pass clicks through automatically under AllowsTransparency=True,
                // while the 4 frosted curved-arc ruler ribbons cleanly intercept long-press without disturbing windows behind!
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                PositionOnMonitor(hwnd);
            }
        };

        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                PositionOnMonitor(hwnd);

            DrawRulers();
            ApplyBubbleThemeBrushes();
            _cursorTimer.Start();
            RootGrid.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = AnimationHelper.EaseOut });
        };

        Closed += (_, _) =>
        {
            _cursorTimer.Stop();
            _longPressTimer.Stop();
        };

        SizeChanged += (_, _) =>
        {
            if (IsLoaded) DrawRulers();
        };
    }

    public void UpdateRoleAndMonitor(WallpaperMonitorInfo monitor, bool isReference, bool isTarget)
    {
        Monitor = monitor;
        _isReference = isReference;
        _isTarget = isTarget;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            PositionOnMonitor(hwnd);
        DrawRulers();
        ApplyBubbleThemeBrushes();
    }

    /// <summary>
    /// Extends or retracts the prominent emerald 0-mark laser beam on this Reference screen
    /// when the user enters or exits precision mode on a target monitor.
    /// </summary>
    public void SetReferenceZeroBeam(bool active, AlignAxis axis)
    {
        double w = _lastCanvasW;
        double h = _lastCanvasH;
        if (w <= 10 || h <= 10) return;

        int myGen = ++_refBeamAnimGen;
        double beamStart = PeakThickness - 2.0;
        double beamLen = Math.Min(PrecisionBeamLen, (axis == AlignAxis.Vertical ? w : h) * 0.35);

        if (active)
        {
            RefBeamA.Visibility = Visibility.Visible;
            RefBeamB.Visibility = Visibility.Visible;

            var dur = TimeSpan.FromMilliseconds(210);
            if (axis == AlignAxis.Vertical)
            {
                double cy = h * 0.5;
                // Left edge emerald beam (starts cleanly outside the '0' pill -> beamLen)
                RefBeamA.X1 = beamStart; RefBeamA.Y1 = cy; RefBeamA.Y2 = cy;
                RefBeamA.BeginAnimation(Line.X2Property, new DoubleAnimation(beamStart, beamLen, dur) { EasingFunction = AnimationHelper.EaseOut });
                // Right edge emerald beam (starts cleanly outside the '0' pill -> w - beamLen)
                RefBeamB.X1 = w - beamStart; RefBeamB.Y1 = cy; RefBeamB.Y2 = cy;
                RefBeamB.BeginAnimation(Line.X2Property, new DoubleAnimation(w - beamStart, w - beamLen, dur) { EasingFunction = AnimationHelper.EaseOut });
            }
            else
            {
                double cx = w * 0.5;
                RefBeamA.X1 = cx; RefBeamA.X2 = cx; RefBeamA.Y1 = beamStart;
                RefBeamA.BeginAnimation(Line.Y2Property, new DoubleAnimation(beamStart, beamLen, dur) { EasingFunction = AnimationHelper.EaseOut });
                RefBeamB.X1 = cx; RefBeamB.X2 = cx; RefBeamB.Y1 = h - beamStart;
                RefBeamB.BeginAnimation(Line.Y2Property, new DoubleAnimation(h - beamStart, h - beamLen, dur) { EasingFunction = AnimationHelper.EaseOut });
            }

            RefBeamA.BeginAnimation(OpacityProperty, new DoubleAnimation(RefBeamA.Opacity, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = AnimationHelper.EaseOut });
            RefBeamB.BeginAnimation(OpacityProperty, new DoubleAnimation(RefBeamB.Opacity, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = AnimationHelper.EaseOut });
        }
        else
        {
            if (RefBeamA.Visibility != Visibility.Visible) return;
            var dur = TimeSpan.FromMilliseconds(160);
            if (axis == AlignAxis.Vertical)
            {
                RefBeamA.BeginAnimation(Line.X2Property, new DoubleAnimation(RefBeamA.X2, beamStart, dur) { EasingFunction = AnimationHelper.EaseInOut });
                RefBeamB.BeginAnimation(Line.X2Property, new DoubleAnimation(RefBeamB.X2, w - beamStart, dur) { EasingFunction = AnimationHelper.EaseInOut });
            }
            else
            {
                RefBeamA.BeginAnimation(Line.Y2Property, new DoubleAnimation(RefBeamA.Y2, beamStart, dur) { EasingFunction = AnimationHelper.EaseInOut });
                RefBeamB.BeginAnimation(Line.Y2Property, new DoubleAnimation(RefBeamB.Y2, h - beamStart, dur) { EasingFunction = AnimationHelper.EaseInOut });
            }

            var fade = new DoubleAnimation(RefBeamA.Opacity, 0, dur) { EasingFunction = AnimationHelper.EaseIn };
            fade.Completed += (_, _) =>
            {
                if (myGen == _refBeamAnimGen)
                {
                    RefBeamA.Visibility = Visibility.Collapsed;
                    RefBeamB.Visibility = Visibility.Collapsed;
                }
            };
            RefBeamA.BeginAnimation(OpacityProperty, fade);
            RefBeamB.BeginAnimation(OpacityProperty, new DoubleAnimation(RefBeamB.Opacity, 0, dur) { EasingFunction = AnimationHelper.EaseIn });
        }
    }

    private void ApplyBubbleThemeBrushes()
    {
        bool dark = ThemeService.IsDarkActive;
        var accent = ThemeService.FrozenBrush(_isReference ? "#10B981" : "#434AF9");
        HoverBubble.Background = ThemeService.FrozenBrush(dark ? "#EE161B28" : "#F5FFFFFF");
        HoverBubble.BorderBrush = accent;
        BubbleDot.Fill = accent;
        BubbleText.Foreground = ThemeService.FrozenBrush(dark ? "#F8FAFC" : "#1E293B");
        HoverTickLine.Stroke = accent;
        HoverTickGlow.Color = _isReference ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x43, 0x4A, 0xF9);
    }

    private void RulerRibbon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(RulerCanvas);
        UpdateHoverForCanvasPoint(pos.X, pos.Y);
        if (_activeEdge == RulerEdge.None) return;

        _isMouseHeldOnRuler = true;
        RulerCanvas.CaptureMouse();
        _longPressTimer.Stop();
        _longPressTimer.Start();
        e.Handled = true;
    }

    private void RulerRibbon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndMouseHold(commit: _isPrecisionMode);
        e.Handled = true;
    }

    private void EnterPrecisionMode(RulerEdge edge)
    {
        _isPrecisionMode = true;
        _precisionEdge = edge;

        var axis = edge is RulerEdge.Left or RulerEdge.Right ? AlignAxis.Vertical : AlignAxis.Horizontal;
        PrecisionModeChanged?.Invoke(this, axis, true);

        // Extend target's active tick line dramatically with soft glow
        double targetLen = Math.Min(PrecisionBeamLen, (axis == AlignAxis.Vertical ? _lastCanvasW : _lastCanvasH) * 0.35);
        AnimateTargetBeamLength(targetLen, 200, AnimationHelper.EaseOut);
        HoverTickLine.StrokeThickness = 2.8;
        HoverTickGlow.BlurRadius = 9;
        HoverTickGlow.Opacity = 0.72;

        // Subtle tactile emphasis on readout bubble
        BubbleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 1.07, TimeSpan.FromMilliseconds(160)) { EasingFunction = AnimationHelper.EaseOut });
        BubbleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 1.07, TimeSpan.FromMilliseconds(160)) { EasingFunction = AnimationHelper.EaseOut });

        // Immediately refresh readout to 1-decimal precision
        if (WindowPlacementService.GetCursorPos(out var pt))
        {
            double cx = (pt.X - Monitor.Left) * (_lastCanvasW / Monitor.Width);
            double cy = (pt.Y - Monitor.Top) * (_lastCanvasH / Monitor.Height);
            UpdatePrecisionDrag(cx, cy);
        }
    }

    private void EndMouseHold(bool commit)
    {
        _longPressTimer.Stop();
        bool wasPrecision = _isPrecisionMode;
        RulerEdge prevEdge = _precisionEdge;
        double committedVal = _precisionTick;

        _isMouseHeldOnRuler = false;
        _isPrecisionMode = false;
        _precisionEdge = RulerEdge.None;
        if (RulerCanvas.IsMouseCaptured) RulerCanvas.ReleaseMouseCapture();

        if (!wasPrecision) return;

        var axis = prevEdge is RulerEdge.Left or RulerEdge.Right ? AlignAxis.Vertical : AlignAxis.Horizontal;
        PrecisionModeChanged?.Invoke(this, axis, false);

        // Retract target beam smoothly back to normal tick length
        AnimateTargetBeamLength(NormalTickHighlightLen, 160, AnimationHelper.EaseInOut);
        HoverTickLine.StrokeThickness = 2.4;
        HoverTickGlow.BlurRadius = 0;
        HoverTickGlow.Opacity = 0;

        BubbleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(BubbleScale.ScaleX, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = AnimationHelper.EaseInOut });
        BubbleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(BubbleScale.ScaleY, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = AnimationHelper.EaseInOut });

        if (commit && double.IsFinite(committedVal))
            PrecisionTickCommitted?.Invoke(this, axis, committedVal);
    }

    private void AnimateTargetBeamLength(double toLen, int ms, IEasingFunction ease)
    {
        double w = _lastCanvasW;
        double h = _lastCanvasH;
        var dur = TimeSpan.FromMilliseconds(ms);
        double fromLen = _currentTickLineLen;
        _currentTickLineLen = toLen;

        if (_activeEdge == RulerEdge.Left)
            HoverTickLine.BeginAnimation(Line.X2Property, new DoubleAnimation(fromLen, toLen, dur) { EasingFunction = ease });
        else if (_activeEdge == RulerEdge.Right)
            HoverTickLine.BeginAnimation(Line.X2Property, new DoubleAnimation(w - fromLen, w - toLen, dur) { EasingFunction = ease });
        else if (_activeEdge == RulerEdge.Top)
            HoverTickLine.BeginAnimation(Line.Y2Property, new DoubleAnimation(fromLen, toLen, dur) { EasingFunction = ease });
        else if (_activeEdge == RulerEdge.Bottom)
            HoverTickLine.BeginAnimation(Line.Y2Property, new DoubleAnimation(h - fromLen, h - toLen, dur) { EasingFunction = ease });
    }

    private void PollCursorHover()
    {
        if (!IsLoaded || _lastCanvasW <= 10 || _lastCanvasH <= 10) return;
        if (!WindowPlacementService.GetCursorPos(out var pt)) return;

        bool lbtnDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

        // If user released mouse button (even outside overlay bounds), cleanly commit & exit precision mode
        if (_isMouseHeldOnRuler && !lbtnDown)
        {
            EndMouseHold(commit: _isPrecisionMode);
            return;
        }

        double cx = (pt.X - Monitor.Left) * (_lastCanvasW / Monitor.Width);
        double cy = (pt.Y - Monitor.Top) * (_lastCanvasH / Monitor.Height);

        if (_isPrecisionMode)
        {
            UpdatePrecisionDrag(cx, cy);
            return;
        }

        if (pt.X < Monitor.Left || pt.X >= Monitor.Right || pt.Y < Monitor.Top || pt.Y >= Monitor.Bottom)
        {
            HideHoverBubble();
            return;
        }

        UpdateHoverForCanvasPoint(cx, cy);
    }

    internal void UpdatePrecisionDrag(double cx, double cy)
    {
        double w = _lastCanvasW;
        double h = _lastCanvasH;
        double clearance = _lastClearance;
        RulerEdge edge = _precisionEdge;
        if (w <= 10 || h <= 10 || edge == RulerEdge.None) return;

        bool vertical = edge is RulerEdge.Left or RulerEdge.Right;
        double rawTick = vertical
            ? (0.5 - cy / h) * 100.0
            : (cx / w - 0.5) * 100.0;
        double precise = Math.Round(Math.Clamp(rawTick, -49.5, 49.5), 1);
        _precisionTick = precise;
        _activeTick = precise;

        string formatted = precise > 0
            ? "+" + precise.ToString("0.0", CultureInfo.InvariantCulture)
            : precise.ToString("0.0", CultureInfo.InvariantCulture);

        BubbleText.Text = formatted;
        HoverBubble.Visibility = Visibility.Visible;
        HoverTickLine.Visibility = Visibility.Visible;
        HoverBubble.Measure(new Size(140, 44));
        double bw = HoverBubble.DesiredSize.Width;
        double bh = HoverBubble.DesiredSize.Height;

        double u = vertical ? (0.5 - precise / 100.0) : (0.5 + precise / 100.0);
        double arcThick = EndThickness + (PeakThickness - EndThickness) * Math.Clamp(4.0 * u * (1.0 - u), 0.0, 1.0);
        double gap = 12.0;

        double targetLeft, targetTop;
        if (edge == RulerEdge.Left)
        {
            double snapY = h * (0.5 - precise / 100.0);
            HoverTickLine.X1 = 0; HoverTickLine.Y1 = snapY; HoverTickLine.Y2 = snapY;
            targetLeft = arcThick + gap;
            targetTop = Math.Clamp(snapY - bh / 2.0, clearance, h - clearance - bh);
        }
        else if (edge == RulerEdge.Right)
        {
            double snapY = h * (0.5 - precise / 100.0);
            HoverTickLine.X1 = w; HoverTickLine.Y1 = snapY; HoverTickLine.Y2 = snapY;
            targetLeft = w - arcThick - gap - bw;
            targetTop = Math.Clamp(snapY - bh / 2.0, clearance, h - clearance - bh);
        }
        else if (edge == RulerEdge.Top)
        {
            double snapX = w * (0.5 + precise / 100.0);
            HoverTickLine.X1 = snapX; HoverTickLine.X2 = snapX; HoverTickLine.Y1 = 0;
            targetLeft = Math.Clamp(snapX - bw / 2.0, clearance, w - clearance - bw);
            targetTop = arcThick + gap;
        }
        else
        {
            double snapX = w * (0.5 + precise / 100.0);
            HoverTickLine.X1 = snapX; HoverTickLine.X2 = snapX; HoverTickLine.Y1 = h;
            targetLeft = Math.Clamp(snapX - bw / 2.0, clearance, w - clearance - bw);
            targetTop = h - arcThick - gap - bh;
        }

        // Direct 60fps tracking during precision drag (zero input lag when aligning across bezels)
        HoverBubble.BeginAnimation(Canvas.LeftProperty, null);
        HoverBubble.BeginAnimation(Canvas.TopProperty, null);
        Canvas.SetLeft(HoverBubble, targetLeft);
        Canvas.SetTop(HoverBubble, targetTop);
        HoverTickLine.BeginAnimation(OpacityProperty, null);
        HoverTickLine.Opacity = 1;
    }

    internal void UpdateHoverForCanvasPoint(double cx, double cy)
    {
        double w = _lastCanvasW;
        double h = _lastCanvasH;
        double clearance = _lastClearance;
        if (w <= 10 || h <= 10) return;

        double hoverBand = PeakThickness + 16.0;

        RulerEdge edge = RulerEdge.None;
        double bestDist = hoverBand + 1;

        if (cy >= clearance && cy <= h - clearance)
        {
            if (cx <= hoverBand && cx < bestDist) { bestDist = cx; edge = RulerEdge.Left; }
            double rightDist = w - cx;
            if (rightDist <= hoverBand && rightDist < bestDist) { bestDist = rightDist; edge = RulerEdge.Right; }
        }
        if (cx >= clearance && cx <= w - clearance)
        {
            if (cy <= hoverBand && cy < bestDist) { bestDist = cy; edge = RulerEdge.Top; }
            double botDist = h - cy;
            if (botDist <= hoverBand && botDist < bestDist) { bestDist = botDist; edge = RulerEdge.Bottom; }
        }

        if (edge == RulerEdge.None)
        {
            HideHoverBubble();
            return;
        }

        bool vertical = edge is RulerEdge.Left or RulerEdge.Right;
        double rawTick = vertical
            ? (0.5 - cy / h) * 100.0
            : (cx / w - 0.5) * 100.0;
        int nearest = Math.Clamp((int)Math.Round(rawTick), -48, 48);

        if (_bubbleVisible && edge == _activeEdge && Math.Abs(nearest - _activeTick) < 0.001)
            return;

        bool wasVisible = _bubbleVisible && edge == _activeEdge;
        _bubbleVisible = true;
        _activeEdge = edge;
        _activeTick = nearest;
        _currentTickLineLen = NormalTickHighlightLen;
        int myGen = ++_bubbleAnimGen;

        BubbleText.Text = nearest > 0 ? $"+{nearest}" : nearest.ToString();
        HoverBubble.Visibility = Visibility.Visible;
        HoverTickLine.Visibility = Visibility.Visible;
        HoverBubble.Measure(new Size(120, 40));
        double bw = HoverBubble.DesiredSize.Width;
        double bh = HoverBubble.DesiredSize.Height;

        double u = vertical ? (0.5 - nearest / 100.0) : (0.5 + nearest / 100.0);
        double arcThick = EndThickness + (PeakThickness - EndThickness) * Math.Clamp(4.0 * u * (1.0 - u), 0.0, 1.0);
        double gap = 10.0;

        HoverTickLine.BeginAnimation(Line.X2Property, null);
        HoverTickLine.BeginAnimation(Line.Y2Property, null);

        double targetLeft, targetTop;
        double slideFromX = 0, slideFromY = 0;

        if (edge == RulerEdge.Left)
        {
            double snapY = h * (0.5 - nearest / 100.0);
            HoverTickLine.X1 = 0; HoverTickLine.Y1 = snapY;
            HoverTickLine.X2 = NormalTickHighlightLen; HoverTickLine.Y2 = snapY;
            targetLeft = arcThick + gap;
            targetTop = Math.Clamp(snapY - bh / 2.0, clearance, h - clearance - bh);
            slideFromX = -7;
        }
        else if (edge == RulerEdge.Right)
        {
            double snapY = h * (0.5 - nearest / 100.0);
            HoverTickLine.X1 = w; HoverTickLine.Y1 = snapY;
            HoverTickLine.X2 = w - NormalTickHighlightLen; HoverTickLine.Y2 = snapY;
            targetLeft = w - arcThick - gap - bw;
            targetTop = Math.Clamp(snapY - bh / 2.0, clearance, h - clearance - bh);
            slideFromX = 7;
        }
        else if (edge == RulerEdge.Top)
        {
            double snapX = w * (0.5 + nearest / 100.0);
            HoverTickLine.X1 = snapX; HoverTickLine.Y1 = 0;
            HoverTickLine.X2 = snapX; HoverTickLine.Y2 = NormalTickHighlightLen;
            targetLeft = Math.Clamp(snapX - bw / 2.0, clearance, w - clearance - bw);
            targetTop = arcThick + gap;
            slideFromY = -7;
        }
        else
        {
            double snapX = w * (0.5 + nearest / 100.0);
            HoverTickLine.X1 = snapX; HoverTickLine.Y1 = h;
            HoverTickLine.X2 = snapX; HoverTickLine.Y2 = h - NormalTickHighlightLen;
            targetLeft = Math.Clamp(snapX - bw / 2.0, clearance, w - clearance - bw);
            targetTop = h - arcThick - gap - bh;
            slideFromY = 7;
        }

        if (!wasVisible)
        {
            HoverBubble.BeginAnimation(Canvas.LeftProperty, null);
            HoverBubble.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(HoverBubble, targetLeft);
            Canvas.SetTop(HoverBubble, targetTop);

            var popDur = TimeSpan.FromMilliseconds(180);
            HoverBubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(155)) { EasingFunction = AnimationHelper.EaseOut });
            BubbleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.86, 1.0, popDur) { EasingFunction = AnimationHelper.EaseOut });
            BubbleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.86, 1.0, popDur) { EasingFunction = AnimationHelper.EaseOut });
            BubbleSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(slideFromX, 0, popDur) { EasingFunction = AnimationHelper.EaseOut });
            BubbleSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(slideFromY, 0, popDur) { EasingFunction = AnimationHelper.EaseOut });
            HoverTickLine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = AnimationHelper.EaseOut });
        }
        else
        {
            var glideDur = TimeSpan.FromMilliseconds(85);
            double curLeft = Canvas.GetLeft(HoverBubble);
            double curTop = Canvas.GetTop(HoverBubble);
            if (double.IsNaN(curLeft)) curLeft = targetLeft;
            if (double.IsNaN(curTop)) curTop = targetTop;

            HoverBubble.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(curLeft, targetLeft, glideDur) { EasingFunction = AnimationHelper.EaseOut });
            HoverBubble.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(curTop, targetTop, glideDur) { EasingFunction = AnimationHelper.EaseOut });

            var pulseDur = TimeSpan.FromMilliseconds(110);
            BubbleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, 1.0, pulseDur) { EasingFunction = AnimationHelper.EaseOut });
            BubbleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, 1.0, pulseDur) { EasingFunction = AnimationHelper.EaseOut });
            HoverTickLine.BeginAnimation(OpacityProperty, null);
            HoverTickLine.Opacity = 1;
        }

        _ = myGen;
    }

    private void HideHoverBubble()
    {
        if (!_bubbleVisible) return;
        _bubbleVisible = false;
        RulerEdge prevEdge = _activeEdge;
        _activeEdge = RulerEdge.None;
        _activeTick = double.NaN;
        int myGen = ++_bubbleAnimGen;

        double tuckX = prevEdge == RulerEdge.Left ? -5 : prevEdge == RulerEdge.Right ? 5 : 0;
        double tuckY = prevEdge == RulerEdge.Top ? -5 : prevEdge == RulerEdge.Bottom ? 5 : 0;

        var dur = TimeSpan.FromMilliseconds(135);
        var fade = new DoubleAnimation(HoverBubble.Opacity, 0, dur) { EasingFunction = AnimationHelper.EaseIn };
        fade.Completed += (_, _) =>
        {
            if (myGen == _bubbleAnimGen && !_bubbleVisible)
            {
                HoverBubble.Visibility = Visibility.Collapsed;
                HoverTickLine.Visibility = Visibility.Collapsed;
            }
        };
        HoverBubble.BeginAnimation(OpacityProperty, fade);
        BubbleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(BubbleScale.ScaleX, 0.86, dur) { EasingFunction = AnimationHelper.EaseIn });
        BubbleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(BubbleScale.ScaleY, 0.86, dur) { EasingFunction = AnimationHelper.EaseIn });
        BubbleSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(BubbleSlide.X, tuckX, dur) { EasingFunction = AnimationHelper.EaseIn });
        BubbleSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(BubbleSlide.Y, tuckY, dur) { EasingFunction = AnimationHelper.EaseIn });
        HoverTickLine.BeginAnimation(OpacityProperty, new DoubleAnimation(HoverTickLine.Opacity, 0, TimeSpan.FromMilliseconds(110)) { EasingFunction = AnimationHelper.EaseIn });
    }

    private void PositionOnMonitor(IntPtr hwnd)
    {
        IntPtr insertAfter = new WindowInteropHelper(_hostDialog).Handle;
        if (insertAfter == IntPtr.Zero) insertAfter = HWND_TOPMOST;
        SetWindowPos(hwnd, insertAfter, Monitor.Left, Monitor.Top, Monitor.Width, Monitor.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private void DrawRulers()
    {
        RulerCanvas.Children.Clear();

        double w = ActualWidth > 10 ? ActualWidth : RulerCanvas.ActualWidth;
        double h = ActualHeight > 10 ? ActualHeight : RulerCanvas.ActualHeight;
        if (w <= 10 || h <= 10)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            w = Monitor.Width / Math.Max(0.5, dpi.DpiScaleX);
            h = Monitor.Height / Math.Max(0.5, dpi.DpiScaleY);
        }

        bool dark = ThemeService.IsDarkActive;
        var ribbonFill = ThemeService.FrozenBrush(dark ? "#CC131722" : "#DEFFFFFF");
        var ribbonBorder = ThemeService.FrozenBrush(dark ? "#42FFFFFF" : "#30434AF9");
        var tickMajor = ThemeService.FrozenBrush(dark ? "#E2E8F0" : "#1E293B");
        var tickMed = ThemeService.FrozenBrush(dark ? "#94A3B8" : "#475569");
        var tickFine = ThemeService.FrozenBrush(dark ? "#5594A3B8" : "#5564748B");
        var labelBrush = ThemeService.FrozenBrush(dark ? "#CBD5E1" : "#334155");
        var zeroAccent = ThemeService.FrozenBrush(_isReference ? "#10B981" : "#434AF9");

        double endThickness = EndThickness;
        double peakThickness = PeakThickness;
        double cornerClearance = Math.Min(46.0, Math.Min(w, h) * 0.06);
        _lastCanvasW = w;
        _lastCanvasH = h;
        _lastClearance = cornerClearance;

        DrawVerticalArcRuler(isLeft: true, w, h, cornerClearance, endThickness, peakThickness,
            ribbonFill, ribbonBorder, tickMajor, tickMed, tickFine, labelBrush, zeroAccent);
        DrawVerticalArcRuler(isLeft: false, w, h, cornerClearance, endThickness, peakThickness,
            ribbonFill, ribbonBorder, tickMajor, tickMed, tickFine, labelBrush, zeroAccent);
        DrawHorizontalArcRuler(isTop: true, w, h, cornerClearance, endThickness, peakThickness,
            ribbonFill, ribbonBorder, tickMajor, tickMed, tickFine, labelBrush, zeroAccent);
        DrawHorizontalArcRuler(isTop: false, w, h, cornerClearance, endThickness, peakThickness,
            ribbonFill, ribbonBorder, tickMajor, tickMed, tickFine, labelBrush, zeroAccent);

        string roleTag = _isReference
            ? (L10n.IsEnglish ? " · Reference" : " · 基准屏")
            : _isTarget
                ? (L10n.IsEnglish ? " · Target" : " · 目标屏")
                : "";
        var idPill = new Border
        {
            Background = ribbonFill,
            BorderBrush = _isReference || _isTarget ? zeroAccent : ribbonBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 5, 11, 5),
            IsHitTestVisible = false
        };
        var idStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        idStack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = zeroAccent,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        idStack.Children.Add(new TextBlock
        {
            Text = $"{(Monitor.IsPrimary ? "★ " : "")}{Monitor.Index} · {Monitor.FriendlyName}{roleTag}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = tickMajor,
            VerticalAlignment = VerticalAlignment.Center
        });
        idPill.Child = idStack;
        Canvas.SetLeft(idPill, peakThickness + 16);
        Canvas.SetTop(idPill, peakThickness + 14);
        RulerCanvas.Children.Add(idPill);
    }

    private Path CreateInteractiveRibbonPath(Geometry geo, Brush fill, Brush border)
    {
        var ribbon = new Path
        {
            Data = geo,
            Fill = fill,
            Stroke = border,
            StrokeThickness = 1,
            Cursor = Cursors.Cross
        };
        ribbon.MouseLeftButtonDown += RulerRibbon_MouseLeftButtonDown;
        ribbon.MouseLeftButtonUp += RulerRibbon_MouseLeftButtonUp;
        return ribbon;
    }

    private void DrawVerticalArcRuler(
        bool isLeft, double w, double h, double clearance, double endThick, double peakThick,
        Brush fill, Brush border, Brush majorBrush, Brush medBrush, Brush fineBrush, Brush labelBrush, Brush zeroAccent)
    {
        double y0 = clearance;
        double y1 = h - clearance;
        if (y1 <= y0 + 80) return;

        double r = 16.0;
        double edgeX = isLeft ? 0 : w;
        double dir = isLeft ? 1.0 : -1.0;

        var fig = new PathFigure { StartPoint = new Point(edgeX, y0), IsClosed = true };
        fig.Segments.Add(new LineSegment(new Point(edgeX + dir * (endThick - r), y0), true));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(edgeX + dir * endThick, y0),
            new Point(edgeX + dir * endThick, y0 + r), true));
        double ctrlX = edgeX + dir * (peakThick + (peakThick - endThick) * 0.85);
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(ctrlX, h * 0.5),
            new Point(edgeX + dir * endThick, y1 - r), true));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(edgeX + dir * endThick, y1),
            new Point(edgeX + dir * (endThick - r), y1), true));
        fig.Segments.Add(new LineSegment(new Point(edgeX, y1), true));

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();

        RulerCanvas.Children.Add(CreateInteractiveRibbonPath(geo, fill, border));

        for (int t = -48; t <= 48; t++)
        {
            double y = h * (0.5 - t / 100.0);
            if (y < y0 + 6 || y > y1 - 6) continue;

            bool isZero = t == 0;
            bool isMajor = t % 10 == 0;
            bool isMed = t % 5 == 0;

            double len = isZero ? 16.0 : isMajor ? 12.0 : isMed ? 8.0 : 4.5;
            double thick = isZero ? 2.4 : isMajor ? 1.5 : isMed ? 1.15 : 0.9;

            RulerCanvas.Children.Add(new Line
            {
                X1 = edgeX,
                Y1 = y,
                X2 = edgeX + dir * len,
                Y2 = y,
                Stroke = isZero ? zeroAccent : isMajor ? majorBrush : isMed ? medBrush : fineBrush,
                StrokeThickness = thick,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });

            if (isZero)
            {
                var zeroPill = new Border
                {
                    Background = zeroAccent,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6.5, 1.5, 6.5, 1.5),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "0",
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White
                    }
                };
                zeroPill.Measure(new Size(60, 30));
                double px = isLeft ? (len + 5) : (w - len - 5 - zeroPill.DesiredSize.Width);
                Canvas.SetLeft(zeroPill, px);
                Canvas.SetTop(zeroPill, y - zeroPill.DesiredSize.Height / 2.0);
                RulerCanvas.Children.Add(zeroPill);
            }
            else if (isMajor)
            {
                string txt = t > 0 ? $"+{t}" : t.ToString();
                var tb = new TextBlock
                {
                    Text = txt,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = labelBrush,
                    IsHitTestVisible = false
                };
                tb.Measure(new Size(40, 20));
                double tx = isLeft ? (len + 4) : (w - len - 4 - tb.DesiredSize.Width);
                Canvas.SetLeft(tb, tx);
                Canvas.SetTop(tb, y - tb.DesiredSize.Height / 2.0);
                RulerCanvas.Children.Add(tb);
            }
        }
    }

    private void DrawHorizontalArcRuler(
        bool isTop, double w, double h, double clearance, double endThick, double peakThick,
        Brush fill, Brush border, Brush majorBrush, Brush medBrush, Brush fineBrush, Brush labelBrush, Brush zeroAccent)
    {
        double x0 = clearance;
        double x1 = w - clearance;
        if (x1 <= x0 + 80) return;

        double r = 16.0;
        double edgeY = isTop ? 0 : h;
        double dir = isTop ? 1.0 : -1.0;

        var fig = new PathFigure { StartPoint = new Point(x0, edgeY), IsClosed = true };
        fig.Segments.Add(new LineSegment(new Point(x0, edgeY + dir * (endThick - r)), true));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(x0, edgeY + dir * endThick),
            new Point(x0 + r, edgeY + dir * endThick), true));
        double ctrlY = edgeY + dir * (peakThick + (peakThick - endThick) * 0.85);
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(w * 0.5, ctrlY),
            new Point(x1 - r, edgeY + dir * endThick), true));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Point(x1, edgeY + dir * endThick),
            new Point(x1, edgeY + dir * (endThick - r)), true));
        fig.Segments.Add(new LineSegment(new Point(x1, edgeY), true));

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();

        RulerCanvas.Children.Add(CreateInteractiveRibbonPath(geo, fill, border));

        for (int t = -48; t <= 48; t++)
        {
            double x = w * (0.5 + t / 100.0);
            if (x < x0 + 6 || x > x1 - 6) continue;

            bool isZero = t == 0;
            bool isMajor = t % 10 == 0;
            bool isMed = t % 5 == 0;

            double len = isZero ? 15.0 : isMajor ? 11.0 : isMed ? 7.5 : 4.2;
            double thick = isZero ? 2.4 : isMajor ? 1.5 : isMed ? 1.15 : 0.9;

            RulerCanvas.Children.Add(new Line
            {
                X1 = x,
                Y1 = edgeY,
                X2 = x,
                Y2 = edgeY + dir * len,
                Stroke = isZero ? zeroAccent : isMajor ? majorBrush : isMed ? medBrush : fineBrush,
                StrokeThickness = thick,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });

            if (isZero)
            {
                var zeroPill = new Border
                {
                    Background = zeroAccent,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6.5, 1.5, 6.5, 1.5),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "0",
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White
                    }
                };
                zeroPill.Measure(new Size(60, 30));
                double py = isTop ? (len + 4) : (h - len - 4 - zeroPill.DesiredSize.Height);
                Canvas.SetLeft(zeroPill, x - zeroPill.DesiredSize.Width / 2.0);
                Canvas.SetTop(zeroPill, py);
                RulerCanvas.Children.Add(zeroPill);
            }
            else if (isMajor)
            {
                string txt = t > 0 ? $"+{t}" : t.ToString();
                var tb = new TextBlock
                {
                    Text = txt,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = labelBrush,
                    IsHitTestVisible = false
                };
                tb.Measure(new Size(40, 20));
                double ty = isTop ? (len + 3) : (h - len - 3 - tb.DesiredSize.Height);
                Canvas.SetLeft(tb, x - tb.DesiredSize.Width / 2.0);
                Canvas.SetTop(tb, ty);
                RulerCanvas.Children.Add(tb);
            }
        }
    }
}
