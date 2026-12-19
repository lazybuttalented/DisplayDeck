using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow
{
    private bool _suppressSettingsToggles;
    private int _startupSubOptionAnimGen;

    private void UpdateThemePillVisual(string theme, bool animate)
    {
        double targetX = theme switch
        {
            "light" => 42.0,
            "dark" => 84.0,
            _ => 0.0 // "system"
        };

        if (animate)
        {
            ThemeActiveIndicatorX.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(ThemeActiveIndicatorX.X, targetX, TimeSpan.FromMilliseconds(220)) { EasingFunction = AnimationHelper.EaseInOut });
        }
        else
        {
            ThemeActiveIndicatorX.BeginAnimation(TranslateTransform.XProperty, null);
            ThemeActiveIndicatorX.X = targetX;
        }

        Color activeStroke = GetThemeColor("TextPrimaryBrush", Color.FromRgb(0x25, 0x25, 0x25));
        Color inactiveStroke = GetThemeColor("TextMutedBrush", Color.FromRgb(0x90, 0x97, 0xA5));
        AnimationHelper.AnimateBrushColor(IconThemeSystem, System.Windows.Shapes.Shape.StrokeProperty, theme == "system" ? activeStroke : inactiveStroke, animate, 180);
        AnimationHelper.AnimateBrushColor(IconThemeLight, System.Windows.Shapes.Shape.StrokeProperty, theme == "light" ? activeStroke : inactiveStroke, animate, 180);
        AnimationHelper.AnimateBrushColor(IconThemeDark, System.Windows.Shapes.Shape.StrokeProperty, theme == "dark" ? activeStroke : inactiveStroke, animate, 180);
    }

    private void RefreshSettingsUi(System.Collections.Generic.List<Models.SavedPath>? preCapturedCcdPaths = null)
    {
        var s = L10n.Settings;
        UpdateThemePillVisual(s.Theme, animate: false);

        ApplySegmentStyle(BtnModeRegular, s.DisplayMode != "minimal");
        ApplySegmentStyle(BtnModeMinimal, s.DisplayMode == "minimal");

        _suppressSettingsToggles = true;
        ToggleTray.IsChecked = s.MinimizeToTrayOnClose;
        ToggleStartup.IsChecked = s.LaunchAtStartup;
        ToggleStartupReloadColor.IsChecked = s.ReloadColorProfilesOnStartup;
        ToggleConfirm.IsChecked = s.ConfirmDisplaySwitch;
        _suppressSettingsToggles = false;

        UpdateStartupReloadColorVisibility(s.LaunchAtStartup, animate: false);

        // Launch Display options: Cursor, System, plus each active connected monitor (1, 2, 3...)
        LaunchScreenOptionsPanel.Children.Clear();
        var mons = WindowPlacementService.GetActiveMonitors(preCapturedCcdPaths);

        void AddLaunchBtn(string label, bool selected, Action onClick)
        {
            var b = new Button { Content = label, Padding = new Thickness(13, 7, 13, 7), Margin = new Thickness(0, 0, 8, 8) };
            ApplySegmentStyle(b, selected);
            b.Click += (_, _) => { onClick(); L10n.Save(); RefreshSettingsUi(); };
            LaunchScreenOptionsPanel.Children.Add(b);
        }

        AddLaunchBtn(L10n.T("set.launch.cursor"), s.LaunchScreenMode == "cursor", () => { s.LaunchScreenMode = "cursor"; s.LaunchMonitorUid = ""; });
        AddLaunchBtn(L10n.T("set.launch.system"), s.LaunchScreenMode == "system", () => { s.LaunchScreenMode = "system"; s.LaunchMonitorUid = ""; });

        bool matchedSavedMonitor = false;
        foreach (var m in mons)
        {
            bool isSel = s.LaunchScreenMode == "monitor" &&
                         (m.UidKey.Equals(s.LaunchMonitorUid, StringComparison.OrdinalIgnoreCase) ||
                          m.GdiName.Equals(s.LaunchMonitorUid, StringComparison.OrdinalIgnoreCase));
            if (isSel) matchedSavedMonitor = true;
            string caption = L10n.F("set.launch.screenFmt", m.Index, m.FriendlyName);
            string uidCopy = m.UidKey;
            AddLaunchBtn(caption, isSel, () => { s.LaunchScreenMode = "monitor"; s.LaunchMonitorUid = uidCopy; });
        }

        if (s.LaunchScreenMode == "monitor" && !matchedSavedMonitor && !string.IsNullOrEmpty(s.LaunchMonitorUid))
        {
            AddLaunchBtn(L10n.T("set.launch.savedUnavailable"), true, () => { });
        }

        // Next-Monitor Hotkey display
        if (!_isRecordingHotkey)
        {
            WindowPlacementService.PopulateHotkeyTextBlock(HotkeyRecorderText, s.NextMonitorHotkeyMods, s.NextMonitorHotkeyVk);
            HotkeyRecorderBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        }

        // Per-profile global hotkeys overview
        ProfileHotkeysListPanel.Children.Clear();
        var boundProfiles = _customProfiles.Where(p => p.HotkeyVk != 0).ToList();
        if (boundProfiles.Count == 0)
        {
            var emptyTb = new TextBlock
            {
                Text = L10n.T("set.hk.profilesEmpty"),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 2)
            };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            ProfileHotkeysListPanel.Children.Add(emptyTb);
        }
        else
        {
            foreach (var prof in boundProfiles)
            {
                var pCopy = prof;
                var row = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                row.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTb = new TextBlock
                {
                    Text = prof.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                Grid.SetColumn(nameTb, 0);
                g.Children.Add(nameTb);

                var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var keyPill = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(9, 3.5, 9, 3.5),
                    Margin = new Thickness(0, 0, 8, 0)
                };
                keyPill.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
                var keyTb = new TextBlock
                {
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold
                };
                keyTb.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
                WindowPlacementService.PopulateHotkeyTextBlock(keyTb, prof.HotkeyMods, prof.HotkeyVk);
                keyPill.Child = keyTb;
                rightStack.Children.Add(keyPill);

                var editBtn = new Button
                {
                    Content = "✎",
                    Style = (Style)FindResource("GhostBtn"),
                    Padding = new Thickness(6, 3, 6, 3),
                    FontSize = 12,
                    ToolTip = L10n.T("card.renameTip")
                };
                editBtn.Click += (_, _) => RenameProfile(pCopy);
                rightStack.Children.Add(editBtn);

                Grid.SetColumn(rightStack, 1);
                g.Children.Add(rightStack);
                row.Child = g;
                ProfileHotkeysListPanel.Children.Add(row);
            }
        }
    }

    private void ApplySegmentStyle(Button btn, bool active)
    {
        btn.Style = (Style)FindResource(active ? "PrimaryBtn" : "OutlineBtn");
        btn.FontSize = 12.5;
    }

    private void RefreshSettingsThemeButtonsOnly()
    {
        var s = L10n.Settings;
        UpdateThemePillVisual(s.Theme, animate: false);
        ApplySegmentStyle(BtnModeRegular, s.DisplayMode != "minimal");
        ApplySegmentStyle(BtnModeMinimal, s.DisplayMode == "minimal");
    }

    private void SetTheme(string theme, FrameworkElement? sourceButton = null)
    {
        bool prevDark = ThemeService.IsDarkActive;
        bool nextDark = ThemeService.ResolveIsDark(theme);
        L10n.Settings.Theme = theme;
        L10n.Save();

        if (prevDark != nextDark)
        {
            Point? origin = null;
            if (sourceButton != null && sourceButton.ActualWidth > 0 && sourceButton.ActualHeight > 0)
            {
                try
                {
                    origin = sourceButton.TranslatePoint(
                        new Point(sourceButton.ActualWidth / 2.0, sourceButton.ActualHeight / 2.0),
                        RootLayerHost);
                }
                catch { }
            }
            ApplyThemeWithCrossfade(theme, origin);
        }
        else
        {
            ThemeService.ApplyTheme(theme, this);
            UpdateThemePillVisual(theme, animate: true);
        }
    }

    private void SetThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme("light", BtnThemeLight);
    private void SetThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme("dark", BtnThemeDark);
    private void SetThemeSystem_Click(object sender, RoutedEventArgs e) => SetTheme("system", BtnThemeSystem);

    private void ToggleTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsToggles) return;
        L10n.Settings.MinimizeToTrayOnClose = ToggleTray.IsChecked == true;
        L10n.Save();
    }

    private void UpdateStartupReloadColorVisibility(bool show, bool animate)
    {
        AnimationHelper.AnimateVerticalReveal(
            StartupReloadColorHost,
            StartupReloadColorCard,
            StartupReloadColorTranslate,
            show,
            animate,
            ref _startupSubOptionAnimGen);
    }

    private void ToggleStartup_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsToggles) return;
        bool want = ToggleStartup.IsChecked == true;
        if (StartupService.SetEnabled(want))
        {
            L10n.Settings.LaunchAtStartup = want;
            L10n.Save();
            UpdateStartupReloadColorVisibility(want, animate: true);
            ShowToast(L10n.T(want ? "toast.startupOn" : "toast.startupOff"));
        }
        else
        {
            _suppressSettingsToggles = true;
            ToggleStartup.IsChecked = !want;
            _suppressSettingsToggles = false;
        }
    }

    private void ToggleStartupReloadColor_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsToggles) return;
        bool want = ToggleStartupReloadColor.IsChecked == true;
        L10n.Settings.ReloadColorProfilesOnStartup = want;
        L10n.Save();
        if (want)
            _ = MonitorControlService.SnapshotActiveColorProfilesToSettingsAsync();
        ShowToast(L10n.T(want ? "toast.startupReloadColorOn" : "toast.startupReloadColorOff"));
    }

    private void ToggleConfirm_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsToggles) return;
        bool previous = L10n.Settings.ConfirmDisplaySwitch;
        L10n.Settings.ConfirmDisplaySwitch = ToggleConfirm.IsChecked == true;
        if (!L10n.Save())
        {
            L10n.Settings.ConfirmDisplaySwitch = previous;
            _suppressSettingsToggles = true;
            ToggleConfirm.IsChecked = previous;
            _suppressSettingsToggles = false;
        }
    }

    private async void SetDisplayMode(string mode)
    {
        try
        {
            if (string.Equals(L10n.Settings.DisplayMode, mode, StringComparison.OrdinalIgnoreCase)) return;
            L10n.Settings.DisplayMode = mode;
            L10n.Save();

            if (string.Equals(mode, "minimal", StringComparison.OrdinalIgnoreCase))
            {
                RefreshSettingsUi();
                var outDur = TimeSpan.FromMilliseconds(150);
                SettingsView.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, outDur) { EasingFunction = AnimationHelper.EaseInOut });

                AnimationHelper.AnimateHeaderChrome(AppBadgeBorder, false, animate: true, withGearSpin: false, slideX: -4);
                AnimationHelper.AnimateHeaderChrome(TopStatusContainer, false, animate: true, withGearSpin: false, slideX: -5);
                AnimationHelper.AnimateHeaderChrome(RegularHeaderActions, false, animate: true, withGearSpin: false, slideX: 5);

                if (LeftSidebar.Visibility == Visibility.Visible)
                {
                    LeftSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(LeftSidebar.Opacity, 0, outDur) { EasingFunction = AnimationHelper.EaseInOut });
                    LeftSidebarTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -10, outDur) { EasingFunction = AnimationHelper.EaseInOut });
                }

                await Task.Delay(160);
                if (!IsLoaded || !IsMinimalMode) return;

                SettingsView.Visibility = Visibility.Collapsed;
                SettingsView.BeginAnimation(OpacityProperty, null);
                SettingsView.Opacity = 1;
                SettingsView.RenderTransform = Transform.Identity;

                _activeNav = "workspace";
                ApplyDisplayModeLayout(animate: true);
            }
            else
            {
                _activeNav = "settings";
                ApplyDisplayModeLayout(animate: true);
                RefreshSettingsUi();
            }
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[SetDisplayMode ERROR] {ex}");
        }
    }

    private void SetModeRegular_Click(object sender, RoutedEventArgs e) => SetDisplayMode("regular");
    private void SetModeMinimal_Click(object sender, RoutedEventArgs e) => SetDisplayMode("minimal");

    private void HotkeyRecorder_Click(object sender, MouseButtonEventArgs e)
    {
        _isRecordingHotkey = true;
        HotkeyRecorderBorder.Focus();
        HotkeyRecorderBorder.BorderBrush = (Brush)FindResource("BrandBrush");
        HotkeyRecorderText.Text = L10n.T("set.hk.recording");
    }

    private void HotkeyRecorder_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            _isRecordingHotkey = false;
            RefreshSettingsUi();
        }
    }

    private void HotkeyRecorder_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isRecordingHotkey) return;
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _isRecordingHotkey = false;
            RefreshSettingsUi();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        uint mods = GetCurrentWin32Modifiers();
        if (!WindowPlacementService.IsValidGlobalHotkey(mods, key))
        {
            ShowToast(L10n.T("toast.hotkeyNeedModifier"));
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        string? conflictName = FindInternalHotkeyConflict(mods, vk, excludeProfileId: null, includeNextMonitor: false);
        if (conflictName != null)
        {
            _isRecordingHotkey = false;
            RefreshSettingsUi();
            ShowToast(L10n.F("toast.hotkeyDup", WindowPlacementService.FormatHotkey(mods, vk), conflictName));
            return;
        }

        L10n.Settings.NextMonitorHotkeyMods = mods;
        L10n.Settings.NextMonitorHotkeyVk = vk;
        L10n.Save();

        _isRecordingHotkey = false;
        RegisterAllGlobalHotkeys(showConflictToast: true);
        RefreshSettingsUi();
        ShowToast(L10n.F("toast.hotkeySaved", WindowPlacementService.FormatHotkey(mods, vk)));
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        L10n.Settings.NextMonitorHotkeyMods = 0x0003; // Ctrl + Alt
        L10n.Settings.NextMonitorHotkeyVk = 0x27;     // Right
        L10n.Save();
        _isRecordingHotkey = false;
        RegisterAllGlobalHotkeys(showConflictToast: true);
        RefreshSettingsUi();
        ShowToast(L10n.F("toast.hotkeySaved", WindowPlacementService.FormatHotkey(0x0003, 0x27)));
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e)
    {
        L10n.Settings.NextMonitorHotkeyMods = 0;
        L10n.Settings.NextMonitorHotkeyVk = 0;
        L10n.Save();
        _isRecordingHotkey = false;
        RegisterAllGlobalHotkeys(showConflictToast: false);
        RefreshSettingsUi();
    }

    private void TestNextMonitor_Click(object sender, RoutedEventArgs e) => MoveToNextMonitorAction();
}
