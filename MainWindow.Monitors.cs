using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow
{
    private sealed class MonitorHardwareCache
    {
        public Dictionary<string, MonitorHardwareControlInfo> Controls { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Profiles { get; init; } = new();
        public DateTime ProbedAtUtc { get; init; } = DateTime.UtcNow;
    }

    private readonly Dictionary<string, BrightnessQueue> _brightnessQueues = new(StringComparer.OrdinalIgnoreCase);
    private int _monitorsRenderGeneration;
    private MonitorHardwareCache? _monitorHardwareCache;
    private Task<MonitorHardwareCache>? _inFlightMonitorProbe;
    private readonly Dictionary<string, (AutoBrightnessState State, int? CappedMax)> _autoBrightnessCache = new(StringComparer.OrdinalIgnoreCase);

    private void InvalidateMonitorCache()
    {
        _monitorsRenderGeneration++;
        _monitorHardwareCache = null;
        _inFlightMonitorProbe = null;
    }

    private async Task<MonitorHardwareCache> ProbeMonitorHardwareAsync(Dictionary<string, uint>? techByUid = null)
    {
        if (_inFlightMonitorProbe != null && !_inFlightMonitorProbe.IsCompleted)
            return await _inFlightMonitorProbe;

        var task = Task.Run(() =>
        {
            var controls = MonitorControlService.ProbeAllActiveControls(techByUid);
            var profiles = MonitorControlService.ListInstalledColorProfiles();
            return new MonitorHardwareCache
            {
                Controls = controls,
                Profiles = profiles,
                ProbedAtUtc = DateTime.UtcNow
            };
        });
        _inFlightMonitorProbe = task;
        try
        {
            // Resume on the dispatcher and discard stale hardware after hot-plug.
            var result = await task;
            if (ReferenceEquals(_inFlightMonitorProbe, task))
                _monitorHardwareCache = result;
            return result;
        }
        finally
        {
            if (ReferenceEquals(_inFlightMonitorProbe, task))
                _inFlightMonitorProbe = null;
        }
    }

    private async Task PrewarmMonitorCacheAsync(int delayMs = 0)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            if (_monitorHardwareCache != null) return;
            await ProbeMonitorHardwareAsync();
        }
        catch { }
    }

    private async void RenderMonitorsView()
    {
        int gen = ++_monitorsRenderGeneration;
        MonitorsListPanel.Children.Clear();
        List<LiveMonitorInfo> mons;
        try { mons = DisplayEngine.GetAllAvailableMonitors(); }
        catch (Exception ex)
        {
            MonitorsListPanel.Children.Add(new TextBlock { Text = ex.Message, Foreground = Brushes.Red });
            return;
        }

        // Build OutputTechnology lookup so MonitorControlService knows internal panels for WMI fallback
        var techByUid = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mons.Where(x => x.IsActive))
        {
            string u = DisplayEngine.ExtractUidToken(m.MonitorDevicePath);
            if (!string.IsNullOrEmpty(u)) techByUid[u] = m.OutputTechnology;
        }

        var cached = _monitorHardwareCache;
        var controlHosts = new Dictionary<string, StackPanel>(StringComparer.OrdinalIgnoreCase);
        var tagBars = new Dictionary<string, StackPanel>(StringComparer.OrdinalIgnoreCase);
        var liveSliderUpdaters = new Dictionary<string, Action<MonitorHardwareControlInfo>>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in mons)
        {
            var row = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 14)
            };
            row.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

            var cardStack = new StackPanel();

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            var topLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            topLine.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(m.IsActive ? Color.FromRgb(16, 185, 129) : Color.FromRgb(156, 163, 175)),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var nameTb = new TextBlock { Text = m.ShortLabel, FontSize = 14.5, FontWeight = FontWeights.SemiBold };
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            topLine.Children.Add(nameTb);

            bool dark = ThemeService.IsDarkActive;
            if (m.IsPrimary) AddMiniTag(topLine, L10n.T("mon.primary"), dark ? "#252A54" : "#EEF0FF", dark ? "#818CF8" : "#434AF9");
            if (m.IsCloned) AddMiniTag(topLine, L10n.T("mon.cloned"), dark ? "#0C2D48" : "#E0F2FE", dark ? "#38BDF8" : "#0284C7");
            if (m.HdrEnabled) AddMiniTag(topLine, L10n.T("mon.hdrOn"), dark ? "#3B2B0E" : "#FEF3C7", dark ? "#FBBF24" : "#D97706");
            if (!m.IsActive) AddMiniTag(topLine, L10n.T("mon.off"), dark ? "#2B303D" : "#F3F4F6", dark ? "#9CA3AF" : "#6B7280");
            left.Children.Add(topLine);

            var detTb = new TextBlock
            {
                Text = L10n.F("mon.detailFmt", m.AdapterName, m.PortType, m.ResolutionText, m.RefreshText, m.PositionText),
                FontSize = 12,
                Margin = new Thickness(16, 6, 0, 0)
            };
            detTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            left.Children.Add(detTb);

            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            if (m.IsActive && m.HdrSupported)
            {
                var hdrBtn = new Button
                {
                    Content = m.HdrEnabled ? L10n.T("mon.turnHdrOff") : L10n.T("mon.turnHdrOn"),
                    Style = (Style)FindResource(m.HdrEnabled ? "OutlineBtn" : "PrimaryBtn"),
                    Padding = new Thickness(13, 6, 13, 6),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                hdrBtn.Click += (_, _) =>
                {
                    var luid = new DisplayEngine.LUID { LowPart = m.AdapterLowPart, HighPart = m.AdapterHighPart };
                    bool targetState = !m.HdrEnabled;
                    bool ok = DisplayEngine.SetHdrState(luid, m.TargetId, targetState);
                    string stateWord = L10n.IsEnglish ? (targetState ? "enabled" : "disabled") : (targetState ? "开启" : "关闭");
                    ShowToast(ok ? L10n.F("toast.hdrOk", m.MonitorName, stateWord) : L10n.T("toast.hdrFail"));
                    RefreshAll();
                };
                Grid.SetColumn(hdrBtn, 1);
                g.Children.Add(hdrBtn);
            }

            cardStack.Children.Add(g);

            if (m.IsActive)
            {
                var uidKey = DisplayEngine.ExtractUidToken(m.MonitorDevicePath);
                if (!string.IsNullOrEmpty(uidKey))
                    tagBars[uidKey] = topLine;

                var ctrlHost = new StackPanel { Margin = new Thickness(16, 12, 0, 0) };
                if (cached != null && !string.IsNullOrEmpty(uidKey))
                {
                    // Instant zero-flicker, zero-jump render from warm cache!
                    cached.Controls.TryGetValue(uidKey, out var cachedCtrl);
                    PopulateMonitorControlHost(m, uidKey, ctrlHost, topLine, cachedCtrl, cached.Profiles, gen, liveSliderUpdaters);
                }
                else
                {
                    // Fixed-height skeleton placeholder matching exact 2-row control height so cards NEVER jump vertically
                    ctrlHost.Children.Add(BuildMonitorControlsSkeleton());
                }
                cardStack.Children.Add(ctrlHost);
                if (!string.IsNullOrEmpty(uidKey))
                    controlHosts[uidKey] = ctrlHost;
            }

            row.Child = cardStack;
            MonitorsListPanel.Children.Add(row);
        }

        if (cached != null)
        {
            // Cache was warm -> silently verify in background if stale (>4s) and update slider values in-place without layout flicker
            if ((DateTime.UtcNow - cached.ProbedAtUtc).TotalSeconds >= 4.0)
            {
                try
                {
                    var fresh = await ProbeMonitorHardwareAsync(techByUid);
                    if (gen != _monitorsRenderGeneration) return;
                    foreach (var kv in fresh.Controls)
                    {
                        if (liveSliderUpdaters.TryGetValue(kv.Key, out var updater))
                            updater(kv.Value);
                    }
                }
                catch { }
            }
            return;
        }

        // Cold load or explicit Rescan -> await probe and smoothly fade real controls into the reserved slot
        MonitorHardwareCache probed;
        try { probed = await ProbeMonitorHardwareAsync(techByUid); }
        catch { return; }
        if (gen != _monitorsRenderGeneration) return;

        foreach (var m in mons.Where(x => x.IsActive))
        {
            string uidKey = DisplayEngine.ExtractUidToken(m.MonitorDevicePath);
            if (string.IsNullOrEmpty(uidKey) || !controlHosts.TryGetValue(uidKey, out var host)) continue;

            StopSubtreeAnimations(host);
            host.Children.Clear();
            probed.Controls.TryGetValue(uidKey, out var ctrl);
            tagBars.TryGetValue(uidKey, out var bar);

            PopulateMonitorControlHost(m, uidKey, host, bar, ctrl, probed.Profiles, gen, liveSliderUpdaters);

            // Subtle fade + gentle 3px glide when swapping skeleton -> live controls
            var slide = new TranslateTransform(0, 3);
            host.RenderTransform = slide;
            host.Opacity = 0;
            var dur = TimeSpan.FromMilliseconds(160);
            host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = AnimationHelper.EaseOut });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(3, 0, dur) { EasingFunction = AnimationHelper.EaseOut });
        }
    }

    private static void StopSubtreeAnimations(DependencyObject root)
    {
        if (root is UIElement ue)
            ue.BeginAnimation(OpacityProperty, null);

        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children)
                StopSubtreeAnimations(child);
        }
        else if (root is Decorator dec && dec.Child != null)
        {
            StopSubtreeAnimations(dec.Child);
        }
    }

    private UIElement BuildMonitorControlsSkeleton()
    {
        var panel = new StackPanel { Height = 80 };

        var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 12) };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        panel.Children.Add(divider);

        Border MakeSkeletonBar(double width, double height, Thickness margin)
        {
            var b = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(height / 2.0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = margin,
                Opacity = 0.55
            };
            b.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");

            // Subtle breathing pulse animation
            var pulse = new DoubleAnimation(0.35, 0.72, TimeSpan.FromMilliseconds(750))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = AnimationHelper.SineInOut
            };
            b.BeginAnimation(OpacityProperty, pulse);
            return b;
        }

        // Row 1 placeholder (Brightness slider height)
        var row1 = new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 10) };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.Children.Add(MakeSkeletonBar(86, 10, new Thickness(0, 8, 0, 0)));
        var bar1 = MakeSkeletonBar(double.NaN, 8, new Thickness(4, 9, 52, 0));
        bar1.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(bar1, 1);
        row1.Children.Add(bar1);
        panel.Children.Add(row1);

        // Row 2 placeholder (ICM Color Profile combo height)
        var row2 = new Grid { Height = 31 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.Children.Add(MakeSkeletonBar(108, 10, new Thickness(0, 10, 0, 0)));
        var bar2 = MakeSkeletonBar(double.NaN, 26, new Thickness(4, 2, 160, 0));
        bar2.HorizontalAlignment = HorizontalAlignment.Stretch;
        bar2.CornerRadius = new CornerRadius(6);
        Grid.SetColumn(bar2, 1);
        row2.Children.Add(bar2);
        panel.Children.Add(row2);

        return panel;
    }

    private void PopulateMonitorControlHost(
        LiveMonitorInfo m,
        string uidKey,
        StackPanel host,
        StackPanel? tagBar,
        MonitorHardwareControlInfo? ctrl,
        List<string> installedProfiles,
        int gen,
        Dictionary<string, Action<MonitorHardwareControlInfo>> liveSliderUpdaters)
    {
        if (ctrl != null && ctrl.IsWmiBrightness && tagBar != null)
        {
            bool isDark = ThemeService.IsDarkActive;
            AddMiniTag(tagBar, L10n.T("mon.wmiTag"), isDark ? "#13332B" : "#ECFDF5", isDark ? "#34D399" : "#059669");
        }

        Border? autoDimTag = null;
        Border? rawModeTag = null;
        int? activeCapMax = null;
        if (_autoBrightnessCache.TryGetValue(uidKey, out var initCached) && initCached.CappedMax.HasValue)
            activeCapMax = initCached.CappedMax;
        else if (L10n.Settings.PersistedBrightnessCaps.TryGetValue(uidKey, out int savedCap) && savedCap > 0 && savedCap < 100)
            activeCapMax = savedCap;

        bool isRawMode = L10n.Settings.BrightnessRawModeByUid.TryGetValue(uidKey, out bool rm) && rm;

        void UpdateAutoDimPills(AutoBrightnessState state, int? capMax, Action? onUnlock = null, Action? onToggleRaw = null)
        {
            if (tagBar == null) return;
            if (autoDimTag != null) { tagBar.Children.Remove(autoDimTag); autoDimTag = null; }
            if (rawModeTag != null) { tagBar.Children.Remove(rawModeTag); rawModeTag = null; }
            if (state == AutoBrightnessState.None) return;

            bool isDark = ThemeService.IsDarkActive;
            bool hasCap = state == AutoBrightnessState.BrightnessOverridden && capMax.HasValue;
            string label = hasCap ? L10n.F("mon.brightCapped", capMax!.Value) : L10n.T("mon.alsOn");
            string tip = hasCap ? L10n.F("mon.brightCappedTip", capMax!.Value) : L10n.T("mon.alsOnTip");

            autoDimTag = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isDark ? "#3B1F2B" : "#FFF1F2")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = hasCap ? Cursors.Hand : Cursors.Arrow,
                ToolTip = tip
            };
            autoDimTag.Child = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isDark ? "#FB7185" : "#E11D48"))
            };
            if (hasCap && onUnlock != null)
                autoDimTag.MouseLeftButtonDown += (_, _) => onUnlock();
            tagBar.Children.Add(autoDimTag);

            if (hasCap && onToggleRaw != null)
            {
                rawModeTag = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isDark ? "#242848" : "#EEF0FF")),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = L10n.T("mon.rawModeTip")
                };
                rawModeTag.Child = new TextBlock
                {
                    Text = isRawMode ? L10n.T("mon.rawModeOn") : L10n.T("mon.scaledModeOn"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isDark ? "#818CF8" : "#434AF9"))
                };
                rawModeTag.MouseLeftButtonDown += (_, _) => onToggleRaw();
                tagBar.Children.Add(rawModeTag);
            }
        }

        if (ctrl != null && ctrl.AutoBrightness == AutoBrightnessState.HardwareAlsOn)
            UpdateAutoDimPills(AutoBrightnessState.HardwareAlsOn, null);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 12) };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        host.Children.Add(divider);

        // --- Row 1: Hardware Brightness (DDC/CI or WMI Internal) ---
        var brightGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        var brightLabelStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var sunIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 8,4.8 A 3.2,3.2 0 1 0 8,11.2 A 3.2,3.2 0 1 0 8,4.8 Z M 8,1 V 2.8 M 8,13.2 V 15 M 1,8 H 2.8 M 13.2,8 H 15 M 3.1,3.1 L 4.4,4.4 M 11.6,11.6 L 12.9,12.9 M 12.9,3.1 L 11.6,4.4 M 4.4,11.6 L 3.1,12.9"),
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        sunIcon.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        brightLabelStack.Children.Add(sunIcon);

        var brightLbl = new TextBlock { Text = L10n.T("mon.brightness"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        brightLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        brightLabelStack.Children.Add(brightLbl);
        Grid.SetColumn(brightLabelStack, 0);
        brightGrid.Children.Add(brightLabelStack);

        if (ctrl != null && ctrl.BrightnessSupported)
        {
            int hwMin = ctrl.BrightnessMin;
            int hwMax = ctrl.BrightnessMax > ctrl.BrightnessMin ? ctrl.BrightnessMax : 100;
            int initialPct = MonitorControlService.MapHardwareToBrightnessPercent(ctrl.BrightnessCurrent, hwMin, hwMax);

            var slider = new Slider
            {
                Style = (Style)FindResource("ModernSlider"),
                Minimum = 0,
                Maximum = 100,
                Value = initialPct,
                IsSnapToTickEnabled = true,
                TickFrequency = 1,
                Margin = new Thickness(4, 0, 12, 0)
            };

            var pctText = new TextBlock
            {
                Text = $"{initialPct}%",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            pctText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            string gdiCopy = ctrl.GdiName;
            int physCopy = ctrl.PhysicalIndex;
            bool isWmi = ctrl.IsWmiBrightness;
            string monNameCopy = m.MonitorName;
            string uidCopy = uidKey;
            bool passiveAlsOn = ctrl.AutoBrightness == AutoBrightnessState.HardwareAlsOn;
            int? cappedMax = isWmi ? null : activeCapMax;

            int ToHardwareValue(int sliderPct)
            {
                if (isWmi)
                    return Math.Clamp(sliderPct, 0, 100);
                int effectivePct = (!isRawMode && cappedMax.HasValue && cappedMax.Value > 0)
                    ? Math.Clamp((int)Math.Round(sliderPct * 100.0 / cappedMax.Value), 0, 100)
                    : Math.Clamp(sliderPct, 0, 100);
                return MonitorControlService.MapBrightnessPercentToHardware(effectivePct, hwMin, hwMax);
            }

            int desiredSliderVal = (!isRawMode && cappedMax.HasValue) ? Math.Min(initialPct, cappedMax.Value) : initialPct;
            if (!_brightnessQueues.TryGetValue(uidCopy, out var queue))
                _brightnessQueues[uidCopy] = queue = new BrightnessQueue();
            int confirmedSlider = desiredSliderVal;
            bool suppressSlider = false;

            void ToggleRawMode()
            {
                isRawMode = !isRawMode;
                L10n.Settings.BrightnessRawModeByUid[uidCopy] = isRawMode;
                L10n.Save();
                if (cappedMax.HasValue)
                    UpdateAutoDimPills(AutoBrightnessState.BrightnessOverridden, cappedMax.Value, UnlockCap, ToggleRawMode);
            }

            void UnlockCap()
            {
                cappedMax = null;
                _autoBrightnessCache.Remove(uidCopy);
                L10n.Settings.PersistedBrightnessCaps.Remove(uidCopy);
                L10n.Save();
                UpdateAutoDimPills(passiveAlsOn ? AutoBrightnessState.HardwareAlsOn : AutoBrightnessState.None, null);
                ShowToast(L10n.F("toast.capUnlocked", monNameCopy));
            }

            if (cappedMax.HasValue)
            {
                UpdateAutoDimPills(AutoBrightnessState.BrightnessOverridden, cappedMax.Value, UnlockCap, ToggleRawMode);
                suppressSlider = true;
                slider.Value = desiredSliderVal;
                pctText.Text = $"{desiredSliderVal}%";
                suppressSlider = false;
            }

            // Register silent in-place sync callback so background refreshes update slider smoothly without jumping
            liveSliderUpdaters[uidCopy] = freshCtrl =>
            {
                if (queue.Busy || !freshCtrl.BrightnessSupported) return;
                int freshPct = MonitorControlService.MapHardwareToBrightnessPercent(freshCtrl.BrightnessCurrent, freshCtrl.BrightnessMin, freshCtrl.BrightnessMax);
                int uiVal = (!isRawMode && cappedMax.HasValue)
                    ? Math.Min(freshPct, cappedMax.Value)
                    : freshPct;
                if (uiVal == desiredSliderVal) return;
                suppressSlider = true;
                slider.Value = uiVal;
                pctText.Text = $"{uiVal}%";
                desiredSliderVal = uiVal;
                confirmedSlider = uiVal;
                suppressSlider = false;
            };

            async Task PumpBrightnessAsync()
            {
                int requested = desiredSliderVal;
                int targetHw = ToHardwareValue(requested);
                void OnSent(bool ok)
                {
                    if (!ok)
                    {
                        suppressSlider = true;
                        slider.Value = desiredSliderVal = confirmedSlider;
                        pctText.Text = $"{confirmedSlider}%";
                        suppressSlider = false;
                        ShowToast(L10n.F("toast.brightnessFail", monNameCopy));
                        return;
                    }
                    confirmedSlider = requested;
                    if (_monitorHardwareCache?.Controls.TryGetValue(uidCopy, out var cached) == true)
                        cached.BrightnessCurrent = MonitorControlService.MapBrightnessPercentToHardware(requested, hwMin, hwMax);
                }

                void OnMeasured(int actual)
                {
                    if (isRawMode || cappedMax.HasValue) return;
                    int settledPct = MonitorControlService.MapHardwareToBrightnessPercent(targetHw, hwMin, hwMax);
                    int actualPct = MonitorControlService.MapHardwareToBrightnessPercent(actual, hwMin, hwMax);
                    if (settledPct >= 20 && actualPct <= settledPct - 3 && actualPct > 0)
                    {
                        int detectedCap = Math.Clamp((int)Math.Round(actualPct * 100.0 / settledPct), actualPct, 99);
                        cappedMax = detectedCap;
                        _autoBrightnessCache[uidCopy] = (AutoBrightnessState.BrightnessOverridden, cappedMax);
                        L10n.Settings.PersistedBrightnessCaps[uidCopy] = detectedCap;
                        L10n.Save();

                        UpdateAutoDimPills(AutoBrightnessState.BrightnessOverridden, cappedMax, UnlockCap, ToggleRawMode);
                        suppressSlider = true;
                        int clampedUi = Math.Min(actualPct, detectedCap);
                        slider.Value = clampedUi;
                        pctText.Text = $"{clampedUi}%";
                        desiredSliderVal = clampedUi;
                        confirmedSlider = clampedUi;
                        if (_monitorHardwareCache != null && _monitorHardwareCache.Controls.TryGetValue(uidCopy, out var cachedInfo))
                            cachedInfo.BrightnessCurrent = MonitorControlService.MapBrightnessPercentToHardware(clampedUi, hwMin, hwMax);
                        suppressSlider = false;
                    }
                    else if (!passiveAlsOn)
                    {
                        _autoBrightnessCache.Remove(uidCopy);
                        UpdateAutoDimPills(AutoBrightnessState.None, null);
                    }
                }

                try
                {
                    await queue.SendAsync(() => Task.Run(() => isWmi
                        ? MonitorControlService.TrySetWmiBrightness(targetHw)
                        : MonitorControlService.SetBrightness(gdiCopy, physCopy, targetHw, hwMin, hwMax)),
                        OnSent, isWmi || isRawMode || cappedMax.HasValue ? null :
                            () => Task.Run(() => MonitorControlService.ReadBrightness(gdiCopy, physCopy)),
                        OnMeasured, () => gen == _monitorsRenderGeneration);
                }
                catch (Exception ex)
                {
                    ProfileStore.Log($"[Brightness] {ex.Message}");
                    if (gen == _monitorsRenderGeneration && desiredSliderVal == requested) OnSent(false);
                }
            }

            slider.ValueChanged += (_, ev) =>
            {
                if (suppressSlider) return;
                int newVal = (int)Math.Round(ev.NewValue);
                if (!isRawMode && cappedMax.HasValue && newVal > cappedMax.Value)
                {
                    suppressSlider = true;
                    slider.Value = cappedMax.Value;
                    suppressSlider = false;
                    newVal = cappedMax.Value;
                }
                pctText.Text = $"{newVal}%";
                if (newVal == desiredSliderVal) return;
                desiredSliderVal = newVal;
                _ = PumpBrightnessAsync();
            };

            Grid.SetColumn(slider, 1);
            Grid.SetColumn(pctText, 2);
            brightGrid.Children.Add(slider);
            brightGrid.Children.Add(pctText);
        }
        else
        {
            var naTb = new TextBlock
            {
                Text = L10n.T("mon.brightnessNa"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            naTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetColumn(naTb, 1);
            Grid.SetColumnSpan(naTb, 2);
            brightGrid.Children.Add(naTb);
        }
        host.Children.Add(brightGrid);

        // --- Row 2: ICM / ICC Color Profile ---
        if (ctrl != null && !string.IsNullOrEmpty(ctrl.DeviceKey))
        {
            var colorGrid = new Grid();
            colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
            colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var colorLabelStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var paletteIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 8,1.5 A 6.5,6.5 0 1 0 14.5,8 C 14.5,6.4 13.1,5.7 12,6.4 C 11,7 9.8,6.5 9.8,5.2 C 9.8,3.2 9.5,1.5 8,1.5 Z"),
                StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            paletteIcon.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
            colorLabelStack.Children.Add(paletteIcon);

            var colorLbl = new TextBlock { Text = L10n.T("mon.colorProfile"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            colorLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            colorLabelStack.Children.Add(colorLbl);
            Grid.SetColumn(colorLabelStack, 0);
            colorGrid.Children.Add(colorLabelStack);

            string defaultOption = L10n.T("mon.colorSystemDefault");
            var comboItems = new List<string> { defaultOption };
            comboItems.AddRange(installedProfiles);
            if (!string.IsNullOrEmpty(ctrl.CurrentColorProfile) &&
                !comboItems.Any(x => x.Equals(ctrl.CurrentColorProfile, StringComparison.OrdinalIgnoreCase)))
            {
                comboItems.Insert(1, ctrl.CurrentColorProfile);
            }

            var combo = new ComboBox
            {
                Style = (Style)FindResource("ModernComboBox"),
                ItemsSource = comboItems,
                Margin = new Thickness(4, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            string selected = string.IsNullOrEmpty(ctrl.CurrentColorProfile)
                ? defaultOption
                : comboItems.FirstOrDefault(x => x.Equals(ctrl.CurrentColorProfile, StringComparison.OrdinalIgnoreCase)) ?? defaultOption;
            combo.SelectedItem = selected;

            string gdiCopy = ctrl.GdiName;
            string devKeyCopy = ctrl.DeviceKey;
            string monNameCopy = m.MonitorName;
            string uidCopy = uidKey;
            bool suppressComboEvent = false;

            combo.SelectionChanged += async (_, _) =>
            {
                if (suppressComboEvent) return;
                if (combo.SelectedItem is not string chosen) return;
                colorGrid.IsEnabled = false;
                try
                {
                    if (chosen == defaultOption)
                    {
                        await Task.Run(() => MonitorControlService.ResetColorProfile(gdiCopy, devKeyCopy));
                        L10n.Settings.PreferredColorProfilesByUid.Remove(uidCopy);
                        L10n.Save();
                        if (_monitorHardwareCache != null && _monitorHardwareCache.Controls.TryGetValue(uidCopy, out var ci))
                            ci.CurrentColorProfile = "";
                        ProfileStore.Log($"[Color] Reset color profile on {monNameCopy}");
                        ShowToast(L10n.F("toast.colorReset", monNameCopy));
                    }
                    else
                    {
                        string applied = await Task.Run(() => MonitorControlService.ApplyColorProfile(gdiCopy, devKeyCopy, chosen));
                        L10n.Settings.PreferredColorProfilesByUid[uidCopy] = applied;
                        L10n.Save();
                        if (_monitorHardwareCache != null && _monitorHardwareCache.Controls.TryGetValue(uidCopy, out var ci))
                            ci.CurrentColorProfile = applied;
                        ProfileStore.Log($"[Color] Applied '{applied}' on {monNameCopy}");
                        ShowToast(L10n.F("toast.colorApplied", monNameCopy, applied));
                    }
                }
                catch (Exception ex)
                {
                    AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
                }
                finally { colorGrid.IsEnabled = true; suppressComboEvent = false; }
            };

            Grid.SetColumn(combo, 1);
            colorGrid.Children.Add(combo);

            var btnStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var loadBtn = new Button
            {
                Content = L10n.T("mon.colorLoadBtn"),
                Style = (Style)FindResource("OutlineBtn"),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                Margin = new Thickness(0, 0, 6, 0)
            };
            loadBtn.Click += async (_, _) =>
            {
                var ofd = new OpenFileDialog
                {
                    Title = L10n.T("mon.colorBrowseTitle"),
                    Filter = "ICM / ICC Color Profiles (*.icm;*.icc)|*.icm;*.icc|All Files (*.*)|*.*"
                };
                if (ofd.ShowDialog() == true)
                {
                    colorGrid.IsEnabled = false;
                    try
                    {
                        string file = ofd.FileName;
                        string applied = await Task.Run(() => MonitorControlService.ApplyColorProfile(gdiCopy, devKeyCopy, file));
                        L10n.Settings.PreferredColorProfilesByUid[uidCopy] = applied;
                        L10n.Save();
                        ProfileStore.Log($"[Color] Loaded & applied '{applied}' on {monNameCopy}");
                        suppressComboEvent = true;
                        var freshInstalled = await Task.Run(() => MonitorControlService.ListInstalledColorProfiles());
                        if (_monitorHardwareCache != null)
                        {
                            _monitorHardwareCache.Profiles.Clear();
                            _monitorHardwareCache.Profiles.AddRange(freshInstalled);
                            if (_monitorHardwareCache.Controls.TryGetValue(uidCopy, out var ci))
                                ci.CurrentColorProfile = applied;
                        }
                        var updated = new List<string> { defaultOption };
                        updated.AddRange(freshInstalled);
                        if (!updated.Any(x => x.Equals(applied, StringComparison.OrdinalIgnoreCase)))
                            updated.Insert(1, applied);
                        combo.ItemsSource = updated;
                        combo.SelectedItem = updated.FirstOrDefault(x => x.Equals(applied, StringComparison.OrdinalIgnoreCase));
                        suppressComboEvent = false;
                        ShowToast(L10n.F("toast.colorApplied", monNameCopy, applied));
                    }
                    catch (Exception ex)
                    {
                        AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
                    }
                    finally { colorGrid.IsEnabled = true; suppressComboEvent = false; }
                }
            };
            btnStack.Children.Add(loadBtn);

            var resetBtn = new Button
            {
                Content = L10n.T("mon.colorResetBtn"),
                Style = (Style)FindResource("GhostBtn"),
                Padding = new Thickness(9, 5, 9, 5),
                FontSize = 12
            };
            resetBtn.Click += async (_, _) =>
            {
                colorGrid.IsEnabled = false;
                try
                {
                    await Task.Run(() => MonitorControlService.ResetColorProfile(gdiCopy, devKeyCopy));
                    L10n.Settings.PreferredColorProfilesByUid.Remove(uidCopy);
                    L10n.Save();
                    if (_monitorHardwareCache != null && _monitorHardwareCache.Controls.TryGetValue(uidCopy, out var ci))
                        ci.CurrentColorProfile = "";
                    ProfileStore.Log($"[Color] Reset color profile on {monNameCopy}");
                    suppressComboEvent = true;
                    combo.SelectedItem = defaultOption;
                    suppressComboEvent = false;
                    ShowToast(L10n.F("toast.colorReset", monNameCopy));
                }
                catch (Exception ex)
                {
                    AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
                }
                finally { colorGrid.IsEnabled = true; suppressComboEvent = false; }
            };
            btnStack.Children.Add(resetBtn);

            Grid.SetColumn(btnStack, 2);
            colorGrid.Children.Add(btnStack);
            host.Children.Add(colorGrid);
        }
    }

    private static void AddMiniTag(Panel parent, string text, string bgHex, string fgHex)
    {
        var b = new Border
        {
            Background = ThemeService.FrozenBrush(bgHex),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        b.Child = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeService.FrozenBrush(fgHex)
        };
        parent.Children.Add(b);
    }
}
