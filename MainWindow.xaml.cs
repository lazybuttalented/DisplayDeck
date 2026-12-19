using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow : Window
{
    private List<DisplayProfile> _customProfiles;
    private List<DisplayProfile> _systemPresets = new();
    private string _activeTab = "all";       // "all", "custom", "preset"
    private string _activeNav = "workspace"; // "workspace", "monitors", "tools", "settings"
    private string? _activeProfileId;
    private bool _isRecordingHotkey;
    private bool _pendingMaximizedDrag;
    private Point _dragStartPoint;
    private bool _allowRealExit;
    private bool _hasShownTrayBalloon;
    private readonly bool _startMinimized;

    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _scrollAnimTimer;
    private readonly DispatcherTimer _displayChangeDebounceTimer;
    private readonly DispatcherTimer _resizeRelayoutTimer;
    private DateTime _suppressDisplayChangeUntilUtc = DateTime.MinValue;
    private double _targetScrollOffset;
    private HwndSource? _hwndSource;
    private TrayService? _trayService;
    private int _themeTransitionGen;
    private int _toastGen;
    private bool _toolsCliExpanded;
    private int _toolsCliAnimGen;

    private List<DisplayProfile> AllProfiles => _customProfiles.Concat(_systemPresets).ToList();
    private bool IsMinimalMode => string.Equals(L10n.Settings.DisplayMode, "minimal", StringComparison.OrdinalIgnoreCase);

    public MainWindow(List<DisplayProfile> customProfiles, bool startMinimized = false)
    {
        InitializeComponent();
        _customProfiles = customProfiles;
        _startMinimized = startMinimized;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToastAnimated();
        };

        // Smooth horizontal scroll easing for Minimal Mode mouse wheel
        _scrollAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _scrollAnimTimer.Tick += (_, _) =>
        {
            double current = MinimalScrollViewer.HorizontalOffset;
            double diff = _targetScrollOffset - current;
            if (Math.Abs(diff) < 0.8)
            {
                MinimalScrollViewer.ScrollToHorizontalOffset(_targetScrollOffset);
                _scrollAnimTimer.Stop();
            }
            else
            {
                MinimalScrollViewer.ScrollToHorizontalOffset(current + diff * 0.28);
            }
            UpdateMinimalFadeEdges();
        };

        // Debounced WM_DISPLAYCHANGE auto-refresh when monitors are hotplugged or changed externally
        _displayChangeDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _displayChangeDebounceTimer.Tick += (_, _) =>
        {
            _displayChangeDebounceTimer.Stop();
            InvalidateMonitorCache();
            RefreshAll();
            _ = PrewarmMonitorCacheAsync();
            if (!IsVisible && !string.Equals(L10n.Settings.LaunchScreenMode, "cursor", StringComparison.OrdinalIgnoreCase))
            {
                WindowPlacementService.PositionOnStartup(this, L10n.Settings, showWindow: false);
            }
            if (IsVisible && WindowState != WindowState.Minimized)
                ShowToast(L10n.T("toast.hotplugRefreshed"));
        };

        // 40ms debounce for window edge drag-resize so cards don't rebuild visual tree on every pixel delta
        _resizeRelayoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _resizeRelayoutTimer.Tick += (_, _) =>
        {
            _resizeRelayoutTimer.Stop();
            if (IsMinimalMode && MinimalView.Visibility == Visibility.Visible)
                RenderMinimalCards();
            else if (!IsMinimalMode && WorkspaceView.Visibility == Visibility.Visible)
            {
                double nextW = ComputeResponsiveCardWidth();
                if (Math.Abs(nextW - _lastRenderedCardWidth) >= 4)
                    RenderProfileCards();
            }
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);

            ThemeService.ApplyTheme(L10n.Settings.Theme, this);
            RegisterAllGlobalHotkeys(showConflictToast: false);
        };

        L10n.RetrySave = error => AppDialog.Confirm(this, L10n.T("dlg.errorTitle"),
            (L10n.IsEnglish ? "Settings could not be saved. Retry?\n" : "设置未能保存，是否重试？\n") + error.Message);
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        // Initialize System Tray icon & menu
        _trayService = new TrayService(
            onShowWindow: () => Dispatcher.BeginInvoke(new Action(BringToForegroundFromTrayOrBackground)),
            onApplyProfile: prof => Dispatcher.BeginInvoke(new Action(() => ApplyProfile(prof))),
            onExitRequested: () => Dispatcher.BeginInvoke(new Action(ExitApplication)));

        Loaded += (_, _) =>
        {
            // Keep Startup registry state synced with settings
            L10n.Settings.LaunchAtStartup = StartupService.IsEnabled();

            ApplyLanguageToStaticUi();
            ApplyDisplayModeLayout(animate: false);
            RefreshAll();
            WindowPlacementService.PositionOnStartup(this, L10n.Settings, showWindow: !_startMinimized);
            UpdateWindowStateVisuals();

            if (L10n.Settings.LaunchAtStartup && L10n.Settings.ReloadColorProfilesOnStartup)
            {
                _ = ReloadStartupColorProfilesAsync(delayMs: _startMinimized ? 900 : 500);
            }

            if (_startMinimized)
            {
                RootBorder.Opacity = 0;
                RootScale.ScaleX = 1;
                RootScale.ScaleY = 1;
                RootTranslate.Y = 0;
                Hide();
                return;
            }

            // Smooth startup entrance animation (after layout & positioning settle)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                AnimationHelper.AnimateWindowEntrance(RootBorder, RootScale, RootTranslate, 210)));

            // Pre-warm DDC/CI & ICM monitor cache in background after entrance finishes so Monitors tab opens instantaneously
            _ = PrewarmMonitorCacheAsync(delayMs: 450);
        };

        StateChanged += (_, _) => UpdateWindowStateVisuals();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    public void BringToForegroundFromTrayOrBackground()
    {
        if (!IsVisible)
        {
            // Keep first frame transparent and ensure hidden HWND is already parked on target monitor BEFORE Show()
            RootBorder.BeginAnimation(OpacityProperty, null);
            RootBorder.Opacity = 0;
            RootScale.ScaleX = 0.975;
            RootScale.ScaleY = 0.975;
            RootTranslate.Y = 6;

            var target = WindowPlacementService.ResolveLaunchTargetMonitor(L10n.Settings);
            if (target != null &&
                (string.Equals(L10n.Settings.LaunchScreenMode, "cursor", StringComparison.OrdinalIgnoreCase) ||
                 !WindowPlacementService.IsWindowOnMonitor(this, target)))
            {
                WindowPlacementService.CenterWindowOnMonitor(this, target, showWindow: false);
            }

            Show();
            UpdateWindowStateVisuals();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                AnimationHelper.AnimateWindowEntrance(RootBorder, RootScale, RootTranslate, 175)));
        }
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private bool _exitAfterDisplaySwitch;

    internal void ExitForUninstall()
    {
        // Let the current confirmation/rollback finish before releasing the UI.
        if (_isApplyingProfile) _exitAfterDisplaySwitch = true;
        else ExitApplication();
    }

    public void ExitApplication()
    {
        if (_isApplyingProfile)
        {
            _exitAfterDisplaySwitch = true;
            _ = _pendingSwitch?.Revert();
            return;
        }
        _allowRealExit = true;
        Close();
    }

    private async System.Threading.Tasks.Task ReloadStartupColorProfilesAsync(int delayMs)
    {
        try
        {
            if (delayMs > 0) await System.Threading.Tasks.Task.Delay(delayMs);
            if (_isApplyingProfile || !L10n.Settings.ReloadColorProfilesOnStartup) return;
            var paths = await System.Threading.Tasks.Task.Run(DisplayEngine.CaptureCurrentLayout);
            if (_isApplyingProfile || !L10n.Settings.ReloadColorProfilesOnStartup) return;
            var exactId = DisplayEngine.DetectMatchingProfileId(_customProfiles, paths);
            var matched = _customProfiles.FirstOrDefault(p =>
                p.Id == exactId && p.IncludeBrightnessAndColor && p.Paths.Count > 0);
            int reloaded = await System.Threading.Tasks.Task.Run(() =>
                MonitorControlService.ReloadColorProfilesOnStartup(matched?.Paths));
            if (reloaded > 0)
                InvalidateMonitorCache();
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[Startup Color Reload] {ex.Message}");
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealExit && L10n.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            RootContentGrid.Clip = null;
            ThemeOldBackdrop.Source = null;
            ThemeOldBackdrop.Visibility = Visibility.Collapsed;
            ThemeFadeOverlay.Source = null;
            ThemeFadeOverlay.Visibility = Visibility.Collapsed;
            Hide();

            // Silently pre-position the hidden window onto the configured launch monitor while in tray
            // so the next restore appears directly there with zero cross-monitor flash
            if (!string.Equals(L10n.Settings.LaunchScreenMode, "cursor", StringComparison.OrdinalIgnoreCase))
            {
                WindowPlacementService.PositionOnStartup(this, L10n.Settings, showWindow: false);
            }

            if (!_hasShownTrayBalloon)
            {
                _hasShownTrayBalloon = true;
                _trayService?.ShowMinimizedHint();
            }
            WindowPlacementService.TrimWorkingSetForTray();
            return;
        }
        if (_isApplyingProfile)
        {
            e.Cancel = true;
            ExitApplication();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        L10n.RetrySave = null;
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _displayChangeDebounceTimer.Stop();
        _resizeRelayoutTimer.Stop();
        _scrollAnimTimer.Stop();
        _toastTimer.Stop();
        RootContentGrid.Clip = null;
        ThemeOldBackdrop.Source = null;
        ThemeFadeOverlay.Source = null;
        _trayService?.Dispose();
        _trayService = null;
        try
        {
            UnregisterAllGlobalHotkeys();
            _hwndSource?.RemoveHook(WndProc);
        }
        catch { }
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (string.Equals(L10n.Settings.Theme, "system", StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsLoaded) return;
                bool nextDark = ThemeService.ResolveIsDark("system");
                if (nextDark != ThemeService.IsDarkActive)
                    ApplyThemeWithCrossfade("system");
            }));
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowPlacementService.WM_GETMINMAXINFO)
        {
            WindowPlacementService.HandleWmGetMinMaxInfo(this, hwnd, lParam);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WindowPlacementService.WM_HOTKEY)
        {
            if (HandleWmHotkey(wParam.ToInt32()))
                handled = true;
            return IntPtr.Zero;
        }

        if (msg == WindowPlacementService.WM_DISPLAYCHANGE)
        {
            if (DateTime.UtcNow >= _suppressDisplayChangeUntilUtc)
            {
                _displayChangeDebounceTimer.Stop();
                _displayChangeDebounceTimer.Start();
            }
        }

        return IntPtr.Zero;
    }

    private void ShowToast(string message)
    {
        _toastGen++;
        ToastText.Text = message;
        bool wasVisible = ToastBanner.Visibility == Visibility.Visible && ToastBanner.Opacity > 0.5;
        ToastBanner.Visibility = Visibility.Visible;

        var dur = TimeSpan.FromMilliseconds(190);
        double fromOpacity = wasVisible ? ToastBanner.Opacity : 0.0;
        double fromY = wasVisible ? ToastTranslate.Y : 8.0;
        ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(fromOpacity, 1.0, dur) { EasingFunction = AnimationHelper.EaseOut });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = AnimationHelper.EaseOut });

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToastAnimated()
    {
        int myGen = _toastGen;
        if (ToastBanner.Visibility != Visibility.Visible) return;

        var dur = TimeSpan.FromMilliseconds(180);
        var fade = new DoubleAnimation(ToastBanner.Opacity, 0.0, dur) { EasingFunction = AnimationHelper.EaseIn };
        fade.Completed += (_, _) =>
        {
            if (myGen == _toastGen)
                ToastBanner.Visibility = Visibility.Collapsed;
        };
        ToastBanner.BeginAnimation(OpacityProperty, fade);
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(ToastTranslate.Y, 6.0, dur) { EasingFunction = AnimationHelper.EaseIn });
    }

    private void ApplyLanguageToStaticUi()
    {
        _systemPresets = ProfileStore.GetUniversalPresets();

        Title = L10n.IsEnglish ? "DisplayDeck — Display Workspace" : "DisplayDeck — 多屏场景控制台";
        VersionBtn.ToolTip = L10n.T("header.versionTip");
        AppBadgeText.Text = L10n.T("app.badge");
        HeaderRefreshText.Text = L10n.T("header.refresh");
        HeaderLogBtn.Content = L10n.T("header.log");
        HeaderSettingsBtn.ToolTip = L10n.T("header.settingsTip");
        LangToggleBtn.Content = L10n.T("header.langToggle");
        LangToggleBtn.ToolTip = L10n.T("header.langTip");
        MinBtn.ToolTip = L10n.T("header.min");
        MaxBtn.ToolTip = L10n.T("header.max");
        CloseBtn.ToolTip = L10n.T("header.close");

        NavLblWorkspace.Text = L10n.T("nav.workspace");
        NavLblMonitors.Text = L10n.T("nav.monitors");
        NavLblTools.Text = L10n.T("nav.tools");
        NavLblSettings.Text = L10n.T("nav.settings");

        HeroLeftTitle.Text = L10n.T("hero.leftTitle");
        HeroLeftSub.Text = L10n.T("hero.leftSub");
        HeroRightTitle.Text = L10n.T("hero.rightTitle");
        HeroRightSub.Text = L10n.T("hero.rightSub");
        HeroRightCtaBtn.Content = L10n.T("hero.rightCta");

        SearchPlaceholder.Text = L10n.T("search.placeholder");
        EmptyTitleText.Text = L10n.T("empty.title");
        EmptyCtaBtn.Content = L10n.T("empty.cta");
        FooterHintText.Text = L10n.T("footer.hint");

        MonTitleText.Text = L10n.T("mon.title");
        MonSubText.Text = L10n.T("mon.sub");
        MonRescanText.Text = L10n.T("mon.rescan");
        MonSaveBtn.Content = L10n.T("mon.saveNow");

        ToolsPageTitleText.Text = L10n.T("tools.pageTitle");
        ToolsPageSubText.Text = L10n.T("tools.pageSub");
        ToolsTitleText.Text = L10n.T("tools.title");
        ToolsSubText.Text = L10n.T("tools.sub");
        ToolsCliHeader.Text = L10n.T("tools.cliHeader");
        ToolsCliLines.Text = L10n.IsEnglish
            ? "DisplayDeck.exe --apply \"My Profile Name\"   # Apply a saved custom profile\n" +
              "DisplayDeck.exe --mode extend                # Extend across all connected displays\n" +
              "DisplayDeck.exe --mode primary               # Keep primary display only\n" +
              "DisplayDeck.exe --mode clone                 # Duplicate / mirror displays\n" +
              "DisplayDeck.exe --minimized                  # Start silently in the system tray"
            : "DisplayDeck.exe --apply \"你的配置名\"        # 按名称静默应用自定义配置\n" +
              "DisplayDeck.exe --mode extend                # 扩展全部已连接显示器\n" +
              "DisplayDeck.exe --mode primary               # 仅保留当前主显示器\n" +
              "DisplayDeck.exe --mode clone                 # 镜像复制显示\n" +
              "DisplayDeck.exe --minimized                  # 启动后直接后台驻留托盘";

        ToolsExportLabel.Text = L10n.T("tools.export");
        ToolsExportSub.Text = L10n.T("tools.exportSub");
        ToolsImportLabel.Text = L10n.T("tools.import");
        ToolsImportSub.Text = L10n.T("tools.importSub");
        ToolsShortcutLabel.Text = L10n.T("tools.createDesktop");
        ToolsShortcutSub.Text = L10n.T("tools.createDesktopSub");
        ToolsDataLabel.Text = L10n.T("tools.openData");
        ToolsDataSub.Text = L10n.T("tools.openDataSub");
        ToolsLogLabel.Text = L10n.T("tools.openLog");
        ToolsLogSub.Text = L10n.T("tools.openLogSub");

        ToolsWallpaperTitle.Text = L10n.T("tools.wallpaper.title");
        ToolsWallpaperSub.Text = L10n.T("tools.wallpaper.sub");
        ToolsWallpaperOpenBtn.Content = L10n.T("tools.wallpaper.open");

        ToolsAlignTitle.Text = L10n.T("tools.align.title");
        ToolsAlignSub.Text = L10n.T("tools.align.sub");
        ToolsAlignOpenBtn.Content = L10n.T("tools.align.open");

        // Settings static texts
        SetTitleText.Text = L10n.T("set.title");
        SetSubText.Text = L10n.T("set.sub");
        SetBackMinimalBtn.Content = L10n.T("set.back");
        SetSecAppearance.Text = L10n.T("set.sec.appearance");
        SetThemeLabel.Text = L10n.T("set.theme.label");
        SetThemeSub.Text = L10n.T("set.theme.sub");
        BtnThemeSystem.ToolTip = L10n.T("set.theme.system");
        BtnThemeLight.ToolTip = L10n.T("set.theme.light");
        BtnThemeDark.ToolTip = L10n.T("set.theme.dark");
        SetModeLabel.Text = L10n.T("set.mode.label");
        SetModeSub.Text = L10n.T("set.mode.sub");
        BtnModeRegular.Content = L10n.T("set.mode.regular");
        BtnModeMinimal.Content = L10n.T("set.mode.minimal");

        SetSecGeneral.Text = L10n.T("set.sec.general");
        SetLaunchLabel.Text = L10n.T("set.launch.label");
        SetLaunchSub.Text = L10n.T("set.launch.sub");
        SetTrayLabel.Text = L10n.T("set.tray.label");
        SetTraySub.Text = L10n.T("set.tray.sub");
        SetStartupLabel.Text = L10n.T("set.startup.label");
        SetStartupSub.Text = L10n.T("set.startup.sub");
        SetStartupReloadColorLabel.Text = L10n.T("set.startupReloadColor.label");
        SetStartupReloadColorSub.Text = L10n.T("set.startupReloadColor.sub");
        SetConfirmLabel.Text = L10n.T("set.confirm.label");
        SetConfirmSub.Text = L10n.T("set.confirm.sub");

        SetSecShortcuts.Text = L10n.T("set.sec.shortcuts");
        SetHkNextLabel.Text = L10n.T("set.hk.nextLabel");
        SetHkNextSub.Text = L10n.T("set.hk.nextSub");
        SetHkProfilesLabel.Text = L10n.T("set.hk.profilesLabel");
        SetHkProfilesSub.Text = L10n.T("set.hk.profilesSub");
        BtnHkTest.Content = L10n.T("set.hk.test");
        BtnHkReset.Content = L10n.T("set.hk.reset");
        BtnHkClear.Content = L10n.T("set.hk.clear");
    }

    private void AnimateBackMinimalButton(bool show, bool animate)
    {
        if (!animate)
        {
            SetBackMinimalBtn.BeginAnimation(OpacityProperty, null);
            SetBackMinimalTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SetBackMinimalTransform.X = 0;
            SetBackMinimalBtn.Opacity = show ? 1 : 0;
            SetBackMinimalBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (show)
        {
            SetBackMinimalBtn.Visibility = Visibility.Visible;
            var dur = TimeSpan.FromMilliseconds(170);
            SetBackMinimalBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = AnimationHelper.EaseOut });
            SetBackMinimalTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(5, 0, dur) { EasingFunction = AnimationHelper.EaseOut });
        }
        else if (SetBackMinimalBtn.Visibility == Visibility.Visible)
        {
            var dur = TimeSpan.FromMilliseconds(140);
            var fade = new DoubleAnimation(SetBackMinimalBtn.Opacity, 0, dur) { EasingFunction = AnimationHelper.EaseInOut };
            fade.Completed += (_, _) =>
            {
                if (!IsMinimalMode || _activeNav != "settings")
                    SetBackMinimalBtn.Visibility = Visibility.Collapsed;
            };
            SetBackMinimalBtn.BeginAnimation(OpacityProperty, fade);
            SetBackMinimalTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 4, dur) { EasingFunction = AnimationHelper.EaseInOut });
        }
    }

    private void AnimateTopNavButtonsReveal(int delayStartMs)
    {
        var items = new (FrameworkElement El, TranslateTransform Trans)[]
        {
            (NavItemWorkspace, NavItemTransWorkspace),
            (NavItemMonitors, NavItemTransMonitors),
            (NavItemTools, NavItemTransTools)
        };

        var dur = TimeSpan.FromMilliseconds(200);
        for (int i = 0; i < items.Length; i++)
        {
            var (el, trans) = items[i];
            el.BeginAnimation(OpacityProperty, null);
            trans.BeginAnimation(TranslateTransform.YProperty, null);
            el.Opacity = 0;
            trans.Y = -12;

            var begin = TimeSpan.FromMilliseconds(delayStartMs + i * 45);
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = AnimationHelper.EaseOut });
            trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12, 0, dur) { BeginTime = begin, EasingFunction = AnimationHelper.EaseOut });
        }
    }

    private void ResetTopNavButtonsReveal()
    {
        var items = new (FrameworkElement El, TranslateTransform Trans)[]
        {
            (NavItemWorkspace, NavItemTransWorkspace),
            (NavItemMonitors, NavItemTransMonitors),
            (NavItemTools, NavItemTransTools)
        };
        foreach (var (el, trans) in items)
        {
            el.BeginAnimation(OpacityProperty, null);
            trans.BeginAnimation(TranslateTransform.YProperty, null);
            el.Opacity = 1;
            trans.Y = 0;
        }
    }

    private void UpdateWindowMinSizeForMode()
    {
        if (IsMinimalMode)
        {
            bool inSettings = _activeNav == "settings";
            MinWidth = inSettings ? 580 : 410;
            MinHeight = 560;
        }
        else
        {
            MinWidth = 880;
            MinHeight = 620;
        }

        // If user switches to a view requiring a larger minimum size while not maximized, smoothly grow to fit
        if (WindowState == WindowState.Normal)
        {
            if (Width < MinWidth) Width = MinWidth;
            if (Height < MinHeight) Height = MinHeight;
        }
    }

    private void ApplyDisplayModeLayout(bool animate = false)
    {
        bool minimal = IsMinimalMode;
        UpdateWindowMinSizeForMode();

        AnimationHelper.AnimateHeaderChrome(AppBadgeBorder, !minimal, animate, withGearSpin: false, slideX: -4);
        AnimationHelper.AnimateHeaderChrome(TopStatusContainer, !minimal, animate, withGearSpin: false, slideX: -5);
        AnimationHelper.AnimateHeaderChrome(RegularHeaderActions, !minimal, animate, withGearSpin: false, slideX: 5);
        AnimationHelper.AnimateHeaderChrome(HeaderSettingsBtn, minimal, animate, withGearSpin: true);

        if (minimal)
        {
            LeftSidebar.BeginAnimation(OpacityProperty, null);
            LeftSidebar.BeginAnimation(WidthProperty, null);
            LeftSidebarTransform.BeginAnimation(TranslateTransform.XProperty, null);
            LeftSidebar.Width = 0;
            LeftSidebar.Opacity = 0;
            LeftSidebarTransform.X = 0;
            LeftSidebar.Visibility = Visibility.Collapsed;
        }
        else
        {
            bool wasSidebarCollapsed = LeftSidebar.Visibility != Visibility.Visible || LeftSidebar.ActualWidth < 10;
            LeftSidebar.Visibility = Visibility.Visible;
            if (animate && wasSidebarCollapsed)
            {
                const int sidebarDurMs = 190;
                var dur = TimeSpan.FromMilliseconds(sidebarDurMs);
                LeftSidebarTransform.BeginAnimation(TranslateTransform.XProperty, null);
                LeftSidebarTransform.X = 0;
                LeftSidebar.BeginAnimation(WidthProperty, new DoubleAnimation(LeftSidebar.ActualWidth, 76, dur) { EasingFunction = AnimationHelper.EaseInOut });
                LeftSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(LeftSidebar.Opacity, 1, dur) { EasingFunction = AnimationHelper.EaseInOut });

                // Top-left 3 nav buttons wait for LeftSidebar to finish expanding, then slide down + fade in sequentially
                AnimateTopNavButtonsReveal(delayStartMs: sidebarDurMs);
            }
            else if (animate)
            {
                var dur = TimeSpan.FromMilliseconds(190);
                LeftSidebarTransform.BeginAnimation(TranslateTransform.XProperty, null);
                LeftSidebarTransform.X = 0;
                LeftSidebar.BeginAnimation(WidthProperty, new DoubleAnimation(LeftSidebar.ActualWidth, 76, dur) { EasingFunction = AnimationHelper.EaseInOut });
                LeftSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(LeftSidebar.Opacity, 1, dur) { EasingFunction = AnimationHelper.EaseInOut });
            }
            else
            {
                LeftSidebar.BeginAnimation(WidthProperty, null);
                LeftSidebar.BeginAnimation(OpacityProperty, null);
                LeftSidebarTransform.BeginAnimation(TranslateTransform.XProperty, null);
                LeftSidebar.Width = 76;
                LeftSidebar.Opacity = 1;
                LeftSidebarTransform.X = 0;
                ResetTopNavButtonsReveal();
            }
        }

        MainContentHost.Margin = minimal ? new Thickness(18, 16, 18, 16) : new Thickness(20);
        AnimateBackMinimalButton(minimal && _activeNav == "settings", animate);
        if (minimal || !animate)
            UpdateMinimalSettingsGearVisual(minimal && _activeNav == "settings", animate: false);

        if (minimal)
        {
            bool showSettings = _activeNav == "settings";
            WorkspaceView.Visibility = Visibility.Collapsed;
            MonitorsView.Visibility = Visibility.Collapsed;
            ToolsView.Visibility = Visibility.Collapsed;
            MinimalView.Visibility = showSettings ? Visibility.Collapsed : Visibility.Visible;
            SettingsView.Visibility = showSettings ? Visibility.Visible : Visibility.Collapsed;
            if (!showSettings)
            {
                UpdateMinimalFadeBrushes();
                RenderMinimalCards(animateEntrance: animate);
                if (animate) AnimationHelper.AnimateViewEntrance(MinimalView, offsetY: 8, durationMs: 230);
            }
            else if (animate)
            {
                AnimationHelper.AnimateViewEntrance(SettingsView, offsetY: 8, durationMs: 230);
            }
        }
        else
        {
            MinimalView.Visibility = Visibility.Collapsed;
            SwitchNav(_activeNav, animate);
        }
    }

    private void LangToggle_Click(object sender, RoutedEventArgs e)
    {
        CrossfadeRootTransition(() =>
        {
            L10n.ToggleLanguage();
            ApplyLanguageToStaticUi();
            RefreshAll();
        }, durationMs: 210);
    }

    private void RefreshAll()
    {
        _systemPresets = ProfileStore.GetUniversalPresets();
        var all = AllProfiles;
        List<SavedPath>? activePaths = null;

        try
        {
            // Single CCD capture reused for active-profile detection, top status pill, and Settings monitor list
            activePaths = DisplayEngine.CaptureCurrentLayout();
            _activeProfileId = DisplayEngine.DetectMatchingProfileId(all, activePaths);
            int srcCount = activePaths.Select(p => $"{p.SourceAdapterPath}:{p.SourceId}").Distinct().Count();
            bool hdrOn = activePaths.Any(p => p.HdrEnabled);
            double maxHz = activePaths.Count > 0 ? activePaths.Max(p => p.RefreshHz) : 60;
            var activeProf = all.FirstOrDefault(p => p.Id == _activeProfileId);

            TopStatusText.Text = activeProf != null
                ? L10n.F("status.active", activeProf.Name, $"{maxHz:0}", hdrOn ? " · HDR" : "")
                : L10n.F("status.customLive", srcCount, activePaths.Count, $"{maxHz:0}", hdrOn ? " · HDR" : "");
            StatusDot.Fill = ThemeService.FrozenBrush(Color.FromRgb(16, 185, 129));
        }
        catch (Exception ex)
        {
            _activeProfileId = null;
            TopStatusText.Text = L10n.F("status.error", ex.Message);
            StatusDot.Fill = ThemeService.FrozenBrush(Color.FromRgb(239, 68, 68));
        }

        UpdateTabCounts();
        RenderHeroQuickButtons();
        RenderProfileCards();
        if (IsMinimalMode) RenderMinimalCards();
        if (MonitorsView.Visibility == Visibility.Visible) RenderMonitorsView();
        if (SettingsView.Visibility == Visibility.Visible) RefreshSettingsUi(activePaths);
        _trayService?.RefreshMenu(_customProfiles, _systemPresets, _activeProfileId);
    }

    private RenderTargetBitmap? CaptureLayerSnapshot()
    {
        try
        {
            double w = RootLayerHost.ActualWidth;
            double h = RootLayerHost.ActualHeight;
            if (w <= 10 || h <= 10) return null;

            var dpi = VisualTreeHelper.GetDpi(this);
            int pw = Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX));
            int ph = Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY));

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var vb = new VisualBrush(RootLayerHost) { Stretch = Stretch.Fill };
                dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
            }
            var snapshot = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            snapshot.Render(dv);
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    private void CrossfadeRootTransition(Action applyChanges, int durationMs = 200)
    {
        int myGen = ++_themeTransitionGen;
        var snapshot = CaptureLayerSnapshot();

        if (snapshot != null)
        {
            ThemeFadeOverlay.BeginAnimation(OpacityProperty, null);
            ThemeFadeOverlay.Source = snapshot;
            ThemeFadeOverlay.Opacity = 1.0;
            ThemeFadeOverlay.Visibility = Visibility.Visible;
        }

        applyChanges();

        if (snapshot != null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (myGen != _themeTransitionGen) return;
                var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(durationMs))
                {
                    EasingFunction = AnimationHelper.SineInOut
                };
                fade.Completed += (_, _) =>
                {
                    if (myGen == _themeTransitionGen)
                    {
                        ThemeFadeOverlay.Visibility = Visibility.Collapsed;
                        ThemeFadeOverlay.Source = null;
                    }
                };
                ThemeFadeOverlay.BeginAnimation(OpacityProperty, fade);
            }));
        }
    }

    private void ApplyThemeWithCrossfade(string theme, Point? revealOrigin = null)
    {
        int myGen = ++_themeTransitionGen;
        double w = RootLayerHost.ActualWidth;
        double h = RootLayerHost.ActualHeight;
        var snapshot = CaptureLayerSnapshot();

        Point origin = revealOrigin ?? new Point(w / 2.0, h / 2.0);
        EllipseGeometry? clipEllipse = null;
        double maxRadius = 0;

        if (snapshot != null && w > 10 && h > 10)
        {
            // Keep old theme crisp behind while expanding a circular reveal of the live new theme on top (zero grey-mud midpoint!)
            ThemeFadeOverlay.BeginAnimation(OpacityProperty, null);
            ThemeFadeOverlay.Visibility = Visibility.Collapsed;
            ThemeFadeOverlay.Source = null;

            ThemeOldBackdrop.Source = snapshot;
            ThemeOldBackdrop.Visibility = Visibility.Visible;

            clipEllipse = new EllipseGeometry(origin, 0, 0);
            RootContentGrid.Clip = clipEllipse;

            double d1 = double.Hypot(origin.X, origin.Y);
            double d2 = double.Hypot(w - origin.X, origin.Y);
            double d3 = double.Hypot(origin.X, h - origin.Y);
            double d4 = double.Hypot(w - origin.X, h - origin.Y);
            maxRadius = Math.Max(Math.Max(d1, d2), Math.Max(d3, d4)) + 8.0;
        }

        // Fast synchronous theme swap (<3ms): update DynamicResource brushes + visible theme-bound controls only
        ThemeService.ApplyTheme(theme, targetWindow: null);
        UpdateMinimalFadeBrushes();
        UpdateMinimalSettingsGearVisual(IsMinimalMode && _activeNav == "settings", animate: false);
        SyncNavVisuals(animate: false);
        if (SettingsView.Visibility == Visibility.Visible) RefreshSettingsThemeButtonsOnly();
        else if (IsMinimalMode) RenderMinimalCards();
        else if (WorkspaceView.Visibility == Visibility.Visible) RenderProfileCards();
        else if (MonitorsView.Visibility == Visibility.Visible) RenderMonitorsView();

        if (clipEllipse != null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(420);
            double startR = revealOrigin.HasValue ? 24.0 : 0.0;
            var radAnim = new DoubleAnimation(startR, maxRadius, dur) { EasingFunction = ease };
            radAnim.Completed += (_, _) =>
            {
                if (myGen == _themeTransitionGen)
                {
                    RootContentGrid.Clip = null;
                    ThemeOldBackdrop.Visibility = Visibility.Collapsed;
                    ThemeOldBackdrop.Source = null;
                    ThemeService.ApplyWindowDwmTheme(this, ThemeService.IsDarkActive);
                    if (SettingsView.Visibility == Visibility.Visible)
                    {
                        RenderProfileCards();
                        if (IsMinimalMode) RenderMinimalCards();
                    }
                }
            };
            clipEllipse.BeginAnimation(EllipseGeometry.RadiusXProperty, radAnim);
            clipEllipse.BeginAnimation(EllipseGeometry.RadiusYProperty, new DoubleAnimation(startR, maxRadius, dur) { EasingFunction = ease });
        }
        else
        {
            ThemeService.ApplyWindowDwmTheme(this, ThemeService.IsDarkActive);
        }
    }

    // ==================== NAVIGATION ====================
    private void SwitchNav(string page, bool animate = true)
    {
        string prevNav = _activeNav;
        _activeNav = page;
        if (IsMinimalMode)
        {
            ApplyDisplayModeLayout(animate);
            if (page == "settings") RefreshSettingsUi();
            return;
        }

        WorkspaceView.Visibility = page == "workspace" ? Visibility.Visible : Visibility.Collapsed;
        MonitorsView.Visibility = page == "monitors" ? Visibility.Visible : Visibility.Collapsed;
        ToolsView.Visibility = page == "tools" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        MinimalView.Visibility = Visibility.Collapsed;

        SyncNavVisuals(animate);
        if (animate && prevNav != page)
            PlayNavIconAnimation(page, prevNav);
        else if (!animate)
            NavRotSettings.Angle = page == "settings" ? 180.0 : 0.0;

        if (page == "monitors") RenderMonitorsView();
        if (page == "settings") RefreshSettingsUi();

        if (animate && prevNav != page)
        {
            FrameworkElement activeView = page switch
            {
                "monitors" => MonitorsView,
                "tools" => ToolsView,
                "settings" => SettingsView,
                _ => WorkspaceView
            };
            AnimationHelper.AnimateViewEntrance(activeView, offsetY: 8, durationMs: 230);
        }
    }

    private void PlayNavIconAnimation(string targetPage, string prevPage)
    {
        // If leaving Settings, smoothly unwind gear back to 0°
        if (prevPage == "settings" && targetPage != "settings")
        {
            NavRotSettings.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(NavRotSettings.Angle, 0.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = AnimationHelper.EaseInOut });
        }

        switch (targetPage)
        {
            case "workspace":
            {
                // 4-grid crisp 90° quarter-turn + subtle pop
                NavRotWorkspace.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 90, TimeSpan.FromMilliseconds(260)) { EasingFunction = AnimationHelper.EaseInOut });
                var pop = new DoubleAnimationUsingKeyFrames();
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), AnimationHelper.EaseOut));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), AnimationHelper.EaseInOut));
                NavScaleWorkspace.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                NavScaleWorkspace.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                break;
            }
            case "monitors":
            {
                // Display wake-up gentle lift + elastic screen pulse
                var lift = new DoubleAnimationUsingKeyFrames();
                lift.KeyFrames.Add(new EasingDoubleKeyFrame(-2.4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), AnimationHelper.EaseOut));
                lift.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), AnimationHelper.EaseInOut));
                NavTransMonitors.BeginAnimation(TranslateTransform.YProperty, lift);

                var sx = new DoubleAnimationUsingKeyFrames();
                sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.10, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), AnimationHelper.EaseOut));
                sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), AnimationHelper.EaseInOut));
                var sy = new DoubleAnimationUsingKeyFrames();
                sy.KeyFrames.Add(new EasingDoubleKeyFrame(0.93, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80)), AnimationHelper.EaseOut));
                sy.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(165)), AnimationHelper.EaseOut));
                sy.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), AnimationHelper.EaseInOut));
                NavScaleMonitors.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
                NavScaleMonitors.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
                break;
            }
            case "tools":
            {
                // Lightning bolt lively electric zap tilt + pop
                var zap = new DoubleAnimationUsingKeyFrames();
                zap.KeyFrames.Add(new EasingDoubleKeyFrame(-14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), AnimationHelper.EaseOut));
                zap.KeyFrames.Add(new EasingDoubleKeyFrame(8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175)), AnimationHelper.EaseInOut));
                zap.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), AnimationHelper.EaseInOut));
                NavRotTools.BeginAnimation(RotateTransform.AngleProperty, zap);

                var pop = new DoubleAnimationUsingKeyFrames();
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)), AnimationHelper.EaseOut));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), AnimationHelper.EaseInOut));
                NavScaleTools.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                NavScaleTools.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                break;
            }
            case "settings":
            {
                // Gear smooth 180° half-turn matching Minimal Mode gear language
                NavRotSettings.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(NavRotSettings.Angle, 180.0, TimeSpan.FromMilliseconds(280)) { EasingFunction = AnimationHelper.EaseInOut });
                break;
            }
        }
    }

    private (Border Tile, ScaleTransform Scale)? ResolveNavVisualPair(string? tag) => tag switch
    {
        "workspace" => (NavTileWorkspace, NavScaleWorkspace),
        "monitors" => (NavTileMonitors, NavScaleMonitors),
        "tools" => (NavTileTools, NavScaleTools),
        "settings" => (NavTileSettings, NavScaleSettings),
        _ => null
    };

    private void NavItem_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string tag) return;
        var pair = ResolveNavVisualPair(tag);
        if (pair == null) return;
        var (tile, scale) = pair.Value;

        var dur = TimeSpan.FromMilliseconds(140);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.07, dur) { EasingFunction = AnimationHelper.EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.07, dur) { EasingFunction = AnimationHelper.EaseOut });

        if (tag != _activeNav)
        {
            Color hover = GetThemeColor("HoverFillBrush", Color.FromRgb(0xF2, 0xF2, 0xF4));
            AnimationHelper.AnimateBrushColor(tile, Border.BackgroundProperty, hover, animate: true, durationMs: 140);
        }
    }

    private void NavItem_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string tag) return;
        var pair = ResolveNavVisualPair(tag);
        if (pair == null) return;
        var (tile, scale) = pair.Value;

        var dur = TimeSpan.FromMilliseconds(140);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { EasingFunction = AnimationHelper.EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { EasingFunction = AnimationHelper.EaseOut });

        if (tag != _activeNav)
        {
            Color brand = GetThemeColor("BrandBrush", Color.FromRgb(0x43, 0x4A, 0xF9));
            AnimationHelper.AnimateBrushColor(tile, Border.BackgroundProperty, Color.FromArgb(0, brand.R, brand.G, brand.B), animate: true, durationMs: 140);
        }
    }

    private Color GetThemeColor(string brushKey, Color fallback) =>
        TryFindResource(brushKey) is SolidColorBrush scb ? scb.Color : fallback;

    private void SyncNavVisuals(bool animate)
    {
        SetNavVisual(NavBarWorkspace, NavTileWorkspace, NavIconWorkspace, NavLblWorkspace, _activeNav == "workspace", animate);
        SetNavVisual(NavBarMonitors, NavTileMonitors, NavIconMonitors, NavLblMonitors, _activeNav == "monitors", animate);
        SetNavVisual(NavBarTools, NavTileTools, NavIconTools, NavLblTools, _activeNav == "tools", animate);
        SetNavVisual(NavBarSettings, NavTileSettings, NavIconSettings, NavLblSettings, _activeNav == "settings", animate);
    }

    private void SetNavVisual(Border bar, Border tile, System.Windows.Shapes.Path icon, TextBlock lbl, bool active, bool animate)
    {
        Color brand = GetThemeColor("BrandBrush", Color.FromRgb(0x43, 0x4A, 0xF9));
        Color brandClear = Color.FromArgb(0, brand.R, brand.G, brand.B);
        Color muted = GetThemeColor("TextMutedBrush", Color.FromRgb(0x90, 0x97, 0xA5));

        // Smooth ease-in-out on the blue rounded tile background, icon stroke, and label text
        AnimationHelper.AnimateBrushColor(tile, Border.BackgroundProperty, active ? brand : brandClear, animate, durationMs: 220);
        AnimationHelper.AnimateBrushColor(icon, Shape.StrokeProperty, active ? Colors.White : muted, animate, durationMs: 220);
        AnimationHelper.AnimateBrushColor(lbl, TextBlock.ForegroundProperty, active ? brand : muted, animate, durationMs: 220);
        lbl.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;

        // Smooth ease-in-out on the left accent indicator bar (scaleY + opacity)
        bar.RenderTransformOrigin = new Point(0.5, 0.5);
        if (bar.RenderTransform is not ScaleTransform barScale)
        {
            barScale = new ScaleTransform(1, active ? 1 : 0.45);
            bar.RenderTransform = barScale;
        }

        if (!animate)
        {
            bar.BeginAnimation(OpacityProperty, null);
            barScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            bar.Opacity = active ? 1 : 0;
            barScale.ScaleY = active ? 1 : 0.45;
            bar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(220);
        if (active)
        {
            bar.Visibility = Visibility.Visible;
            bar.BeginAnimation(OpacityProperty, new DoubleAnimation(bar.Opacity, 1, dur) { EasingFunction = AnimationHelper.EaseInOut });
            barScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(barScale.ScaleY, 1.0, dur) { EasingFunction = AnimationHelper.EaseInOut });
        }
        else if (bar.Visibility == Visibility.Visible)
        {
            var fadeOut = new DoubleAnimation(bar.Opacity, 0, dur) { EasingFunction = AnimationHelper.EaseInOut };
            fadeOut.Completed += (_, _) =>
            {
                if (bar.Opacity < 0.02) bar.Visibility = Visibility.Collapsed;
            };
            bar.BeginAnimation(OpacityProperty, fadeOut);
            barScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(barScale.ScaleY, 0.45, dur) { EasingFunction = AnimationHelper.EaseInOut });
        }
    }

    private void UpdateMinimalSettingsGearVisual(bool isSettingsOpen, bool animate)
    {
        Color brand = GetThemeColor("BrandBrush", Color.FromRgb(0x43, 0x4A, 0xF9));
        Color brandClear = Color.FromArgb(0, brand.R, brand.G, brand.B);
        Color primary = GetThemeColor("TextPrimaryBrush", Color.FromRgb(0x25, 0x25, 0x25));

        double targetAngle = isSettingsOpen ? 180.0 : 0.0;
        Color targetBg = isSettingsOpen ? brand : brandClear;
        Color targetStroke = isSettingsOpen ? Colors.White : primary;

        if (!animate)
        {
            HeaderSettingsGearRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            HeaderSettingsGearRotate.Angle = targetAngle;
            AnimationHelper.AnimateBrushColor(HeaderSettingsBg, Border.BackgroundProperty, targetBg, animate: false);
            AnimationHelper.AnimateBrushColor(HeaderSettingsGear, Shape.StrokeProperty, targetStroke, animate: false);
            return;
        }

        var dur = TimeSpan.FromMilliseconds(240);
        HeaderSettingsGearRotate.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(HeaderSettingsGearRotate.Angle, targetAngle, dur) { EasingFunction = AnimationHelper.EaseInOut });
        AnimationHelper.AnimateBrushColor(HeaderSettingsBg, Border.BackgroundProperty, targetBg, animate: true, durationMs: 240);
        AnimationHelper.AnimateBrushColor(HeaderSettingsGear, Shape.StrokeProperty, targetStroke, animate: true, durationMs: 240);
    }

    private void ToggleMinimalSettingsView(bool openSettings)
    {
        _activeNav = openSettings ? "settings" : "workspace";
        UpdateWindowMinSizeForMode();
        UpdateMinimalSettingsGearVisual(openSettings, animate: true);
        AnimateBackMinimalButton(openSettings, animate: true);

        if (openSettings)
        {
            MinimalView.Visibility = Visibility.Collapsed;
            SettingsView.Visibility = Visibility.Visible;
            RefreshSettingsUi();
            AnimationHelper.AnimateViewEntrance(SettingsView, offsetY: 8, durationMs: 230);
        }
        else
        {
            SettingsView.Visibility = Visibility.Collapsed;
            MinimalView.Visibility = Visibility.Visible;
            UpdateMinimalFadeBrushes();
            RenderMinimalCards(animateEntrance: true);
            AnimationHelper.AnimateViewEntrance(MinimalView, offsetY: 8, durationMs: 230);
        }
    }

    private void NavWorkspace_Click(object sender, MouseButtonEventArgs e) => SwitchNav("workspace");
    private void NavMonitors_Click(object sender, MouseButtonEventArgs e) => SwitchNav("monitors");
    private void NavTools_Click(object sender, MouseButtonEventArgs e) => SwitchNav("tools");
    private void NavSettings_Click(object sender, MouseButtonEventArgs e) => SwitchNav("settings");

    private void HeaderSettings_Click(object sender, RoutedEventArgs e)
    {
        ToggleMinimalSettingsView(_activeNav != "settings");
    }

    private void BackFromSettings_Click(object sender, RoutedEventArgs e)
    {
        ToggleMinimalSettingsView(false);
    }

    // ==================== WINDOW CONTROLS ====================
    private void UpdateWindowStateVisuals()
    {
        bool isMax = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = isMax ? new Thickness(0) : new Thickness(1);
        RootBorder.Padding = isMax
            ? WindowPlacementService.GetMaximizedBorderPadding(this)
            : new Thickness(0);

        if (isMax)
        {
            // Re-verify exact rcWork vs WindowRect bleed once Windows completes maximize layout
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (WindowState == WindowState.Maximized)
                    RootBorder.Padding = WindowPlacementService.GetMaximizedBorderPadding(this);
            }));
        }

        MaxIconPath.Data = Geometry.Parse(isMax
            ? "M 2.8,2.2 V 2.0 A 1.4,1.4 0 0 1 4.2,0.6 H 8.0 A 1.4,1.4 0 0 1 9.4,2.0 V 5.8 A 1.4,1.4 0 0 1 8.0,7.2 H 7.8 M 2.0,2.8 H 6.4 A 1.4,1.4 0 0 1 7.8,4.2 V 8.0 A 1.4,1.4 0 0 1 6.4,9.4 H 2.0 A 1.4,1.4 0 0 1 0.6,8.0 V 4.2 A 1.4,1.4 0 0 1 2.0,2.8 Z"
            : "M 2.3,0.6 H 7.7 A 1.7,1.7 0 0 1 9.4,2.3 V 7.7 A 1.7,1.7 0 0 1 7.7,9.4 H 2.3 A 1.7,1.7 0 0 1 0.6,7.7 V 2.3 A 1.7,1.7 0 0 1 2.3,0.6 Z");
    }

    private void Version_Click(object sender, RoutedEventArgs e)
    {
        ShowToast($"DisplayDeck v{App.AppVersion}");
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _pendingMaximizedDrag = false;
            Maximize_Click(sender, e);
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (WindowState == WindowState.Maximized)
            {
                _pendingMaximizedDrag = true;
                _dragStartPoint = e.GetPosition(this);
            }
            else
            {
                DragMove();
            }
        }
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pendingMaximizedDrag) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pendingMaximizedDrag = false;
            return;
        }

        Point cur = e.GetPosition(this);
        if (Math.Abs(cur.X - _dragStartPoint.X) < 5 && Math.Abs(cur.Y - _dragStartPoint.Y) < 5)
            return;

        _pendingMaximizedDrag = false;
        double xRatio = ActualWidth > 0 ? cur.X / ActualWidth : 0.5;
        double yOffset = Math.Clamp(cur.Y, 8, 52);

        WindowPlacementService.GetCursorPos(out var screenPt);
        var dpi = VisualTreeHelper.GetDpi(this);
        double cursorDipX = screenPt.X / dpi.DpiScaleX;
        double cursorDipY = screenPt.Y / dpi.DpiScaleY;

        WindowState = WindowState.Normal;
        double targetW = RestoreBounds.Width > 200 ? RestoreBounds.Width : Width;
        Left = cursorDipX - targetW * xRatio;
        Top = cursorDipY - yOffset;

        try { DragMove(); } catch { }
    }

    private void Header_MouseUp(object sender, MouseButtonEventArgs e) => _pendingMaximizedDrag = false;

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(380)) { EasingFunction = AnimationHelper.EaseInOut };
        HeaderRefreshRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        MonRescanRotate.BeginAnimation(RotateTransform.AngleProperty, spin);

        _autoBrightnessCache.Clear();
        InvalidateMonitorCache();
        RefreshAll();
        if (MonitorsView.Visibility != Visibility.Visible)
            _ = PrewarmMonitorCacheAsync();
        ShowToast(L10n.T("toast.refreshed"));
    }

    private void ToolsCliAccordion_Click(object sender, RoutedEventArgs e)
    {
        _toolsCliExpanded = !_toolsCliExpanded;
        AnimationHelper.AnimateVerticalReveal(
            ToolsCliAccordionHost,
            ToolsCliAccordionBody,
            ToolsCliAccordionTranslate,
            _toolsCliExpanded,
            animate: true,
            ref _toolsCliAnimGen);

        ToolsCliChevronRotate.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(ToolsCliChevronRotate.Angle, _toolsCliExpanded ? 180 : 0, TimeSpan.FromMilliseconds(210))
            { EasingFunction = AnimationHelper.EaseInOut });
    }

    private void OpenWallpaperTool_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new WallpaperDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.AppliedMonitorCount > 0)
            ShowToast(L10n.F("wp.appliedToast", dlg.AppliedMonitorCount));
    }

    private void OpenAlignTool_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DisplayAlignDialog { Owner = this };
        dlg.ShowDialog();
        if (dlg.DidApplyAnyChange)
            RefreshAll();
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(ProfileStore.LogPath)) ProfileStore.Log("DisplayDeck log initialized");
            Process.Start(new ProcessStartInfo(ProfileStore.LogPath) { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ProfileStore.DataDir);
            Process.Start(new ProcessStartInfo(ProfileStore.DataDir) { UseShellExecute = true });
        }
        catch { }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
        UpdateWindowStateVisuals();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
