using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class TrayMenuWindow : Window
{
    private const double OuterMarginDip = 14.0;
    private const double SubmenuApproxWidthDip = 224.0;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private readonly WindowPlacementService.POINT _anchorCursorPhys;
    private readonly Action _onShowWindow;
    private readonly Action<DisplayProfile> _onApplyProfile;
    private readonly Action _onExitRequested;
    private readonly DispatcherTimer _submenuCloseTimer;

    private bool _isDismissing;
    private bool _pointerInPresetsTrigger;
    private bool _pointerInPresetsPopup;
    private bool _openSubmenuLeft;

    public TrayMenuWindow(
        List<DisplayProfile> customProfiles,
        List<DisplayProfile> systemPresets,
        string? activeProfileId,
        WindowPlacementService.POINT anchorCursorPhys,
        Action onShowWindow,
        Action<DisplayProfile> onApplyProfile,
        Action onExitRequested)
    {
        InitializeComponent();

        _anchorCursorPhys = anchorCursorPhys;
        _onShowWindow = onShowWindow;
        _onApplyProfile = onApplyProfile;
        _onExitRequested = onExitRequested;

        _submenuCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _submenuCloseTimer.Tick += (_, _) =>
        {
            _submenuCloseTimer.Stop();
            if (!_pointerInPresetsTrigger && !_pointerInPresetsPopup)
                PresetsPopup.IsOpen = false;
        };

        // Keep window off-screen while WPF measures exact size and target monitor DPI
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;

        // Slightly deeper shadow on Dark theme so floating card edges stay crisp
        double shadowOpacity = ThemeService.IsDarkActive ? 0.42 : 0.16;
        MenuShadow.Opacity = shadowOpacity;
        SubmenuShadow.Opacity = shadowOpacity;

        BuildMenuItems(customProfiles, systemPresets, activeProfileId);

        Loaded += OnLoaded;
        Deactivated += (_, _) => DismissImmediate();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DismissImmediate();
            }
        };
    }

    private void BuildMenuItems(List<DisplayProfile> customProfiles, List<DisplayProfile> systemPresets, string? activeProfileId)
    {
        ProfilesHeaderText.Text = L10n.T("tray.myProfiles");
        PresetsLabelText.Text = L10n.T("tray.presets");
        ShowWindowText.Text = L10n.T("tray.show");
        ExitAppText.Text = L10n.T("tray.exit");

        ProfilesListPanel.Children.Clear();
        if (customProfiles.Count == 0)
        {
            ProfilesListPanel.Children.Add(new TextBlock
            {
                Text = L10n.T("tray.noProfiles"),
                FontSize = 13,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(18, 6, 18, 8)
            });
        }
        else
        {
            foreach (var prof in customProfiles)
            {
                bool active = prof.Id == activeProfileId;
                var pCopy = prof;

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameText = new TextBlock
                {
                    Text = prof.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.Normal,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameText, 0);
                rowGrid.Children.Add(nameText);

                if (prof.HotkeyVk != 0)
                {
                    var hkText = new TextBlock
                    {
                        FontSize = 11,
                        Foreground = (Brush)FindResource("TextMutedBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(12, 0, 0, 0)
                    };
                    WindowPlacementService.PopulateHotkeyTextBlock(hkText, prof.HotkeyMods, prof.HotkeyVk);
                    Grid.SetColumn(hkText, 1);
                    rowGrid.Children.Add(hkText);
                }

                if (active)
                {
                    var activeDot = new Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Fill = ThemeService.FrozenBrush("#10B981"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 2, 0)
                    };
                    Grid.SetColumn(activeDot, 2);
                    rowGrid.Children.Add(activeDot);
                }

                var btn = new Button
                {
                    Style = (Style)FindResource("TrayMenuItemBtn"),
                    Content = rowGrid
                };
                btn.MouseEnter += NonPresetItem_MouseEnter;
                btn.Click += (_, _) =>
                {
                    DismissImmediate();
                    _onApplyProfile(pCopy);
                };
                ProfilesListPanel.Children.Add(btn);
            }
        }

        PresetsListPanel.Children.Clear();
        foreach (var preset in systemPresets)
        {
            var pCopy = preset;
            var btn = new Button
            {
                Style = (Style)FindResource("TrayMenuItemBtn"),
                Content = new TextBlock
                {
                    Text = preset.Name,
                    FontSize = 13.5,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            btn.Click += (_, _) =>
            {
                DismissImmediate();
                _onApplyProfile(pCopy);
            };
            PresetsListPanel.Children.Add(btn);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        bool openUpward = PositionNearCursor(hwnd);

        // Steal foreground from Shell_TrayWnd so clicking anywhere outside fires Deactivated reliably
        if (hwnd != IntPtr.Zero)
            WindowPlacementService.SetForegroundWindow(hwnd);
        Activate();
        Focus();

        AnimateOpen(openUpward);
    }

    private bool PositionNearCursor(IntPtr hwnd)
    {
        if (!WindowPlacementService.GetMonitorWorkAreaForPoint(
                _anchorCursorPhys, out var rcWork, out double monDpiX, out double monDpiY))
        {
            return true;
        }

        // First jump onto the target monitor (still transparent) so WPF's per-monitor DPI matches that screen
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, rcWork.Left, rcWork.Top, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            UpdateLayout();
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : monDpiX;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : monDpiY;

        int winPhysW = (int)Math.Round(ActualWidth * scaleX);
        int winPhysH = (int)Math.Round(ActualHeight * scaleY);
        int padX = (int)Math.Round(OuterMarginDip * scaleX);
        int padY = (int)Math.Round(OuterMarginDip * scaleY);
        int edgeGap = (int)Math.Round(8 * scaleY);

        int cardW = Math.Max(120, winPhysW - 2 * padX);
        int cardH = Math.Max(80, winPhysH - 2 * padY);

        // Align visible card neatly near the tray icon, clamped inside the monitor's work area
        int cardX = _anchorCursorPhys.X - cardW + (int)Math.Round(28 * scaleX);
        int minCardX = rcWork.Left + edgeGap;
        int maxCardX = Math.Max(minCardX, rcWork.Right - edgeGap - cardW);
        cardX = Math.Clamp(cardX, minCardX, maxCardX);

        bool openUpward = true;
        int cardY = Math.Min(_anchorCursorPhys.Y, rcWork.Bottom) - cardH - edgeGap;
        if (cardY < rcWork.Top + edgeGap)
        {
            openUpward = false;
            cardY = Math.Max(_anchorCursorPhys.Y, rcWork.Top) + edgeGap;
        }

        int minCardY = rcWork.Top + edgeGap;
        int maxCardY = Math.Max(minCardY, rcWork.Bottom - edgeGap - cardH);
        cardY = Math.Clamp(cardY, minCardY, maxCardY);

        int winX = cardX - padX;
        int winY = cardY - padY;

        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HWND_TOPMOST, winX, winY, 0, 0, SWP_NOSIZE | SWP_SHOWWINDOW);

        // Decide whether the floating submenu should expand to the left or right of the main card
        int submenuPhysW = (int)Math.Round(SubmenuApproxWidthDip * scaleX);
        _openSubmenuLeft = (cardX + cardW + submenuPhysW) > (rcWork.Right - edgeGap);

        return openUpward;
    }

    private void AnimateOpen(bool openUpward)
    {
        MenuCard.RenderTransformOrigin = openUpward ? new Point(0.5, 1.0) : new Point(0.5, 0.0);
        double startY = openUpward ? 7.0 : -7.0;

        var dur = TimeSpan.FromMilliseconds(155);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        MenuCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        MenuTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, dur) { EasingFunction = ease });
        MenuScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
        MenuScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
    }

    private void OpenSubmenu()
    {
        _submenuCloseTimer.Stop();
        if (PresetsPopup.IsOpen) return;

        PresetsPopup.Placement = _openSubmenuLeft ? PlacementMode.Left : PlacementMode.Right;
        PresetsPopup.HorizontalOffset = _openSubmenuLeft ? 5 : -5;
        PresetsPopup.VerticalOffset = -18;
        PresetsPopup.IsOpen = true;

        var dur = TimeSpan.FromMilliseconds(130);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double startX = _openSubmenuLeft ? 6.0 : -6.0;
        SubmenuCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        SubmenuTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, dur) { EasingFunction = ease });
    }

    private void PresetsTrigger_MouseEnter(object sender, MouseEventArgs e)
    {
        _pointerInPresetsTrigger = true;
        OpenSubmenu();
    }

    private void PresetsTrigger_MouseLeave(object sender, MouseEventArgs e)
    {
        _pointerInPresetsTrigger = false;
        _submenuCloseTimer.Stop();
        _submenuCloseTimer.Start();
    }

    private void PresetsTrigger_Click(object sender, RoutedEventArgs e)
    {
        OpenSubmenu();
    }

    private void PresetsPopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _pointerInPresetsPopup = true;
        _submenuCloseTimer.Stop();
    }

    private void PresetsPopup_MouseLeave(object sender, MouseEventArgs e)
    {
        _pointerInPresetsPopup = false;
        _submenuCloseTimer.Stop();
        _submenuCloseTimer.Start();
    }

    private void NonPresetItem_MouseEnter(object sender, MouseEventArgs e)
    {
        _pointerInPresetsTrigger = false;
        if (!_pointerInPresetsPopup)
            PresetsPopup.IsOpen = false;
    }

    private void ShowWindow_Click(object sender, RoutedEventArgs e)
    {
        DismissImmediate();
        _onShowWindow();
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        DismissImmediate();
        _onExitRequested();
    }

    public void DismissImmediate()
    {
        if (_isDismissing) return;
        _isDismissing = true;
        _submenuCloseTimer.Stop();
        PresetsPopup.IsOpen = false;
        try { Close(); } catch { }
    }
}
