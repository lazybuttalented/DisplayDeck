using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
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
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow
{
    private bool _isApplyingProfile;
    private double _lastRenderedCardWidth = 256;
    private Popup? _activeCardMenuPopup;
    private Button? _lastClosedCardMenuBtn;
    private DateTime _lastClosedCardMenuUtc = DateTime.MinValue;

    private void CloseActiveCardMenu()
    {
        if (_activeCardMenuPopup != null)
        {
            _activeCardMenuPopup.IsOpen = false;
            _activeCardMenuPopup = null;
        }
    }

    private static System.Windows.Shapes.Path CreatePushpinIcon(bool isPinned, double size, Brush stroke, Brush fill)
    {
        // Minimalist geometric rounded-block pushpin with a subtle 30-degree tilt
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(
                "M 5.3,1.2 H 10.7 A 1.1,1.1 0 0 1 11.8,2.3 V 2.8 A 1.0,1.0 0 0 1 10.8,3.8 V 7.4 H 11.6 A 1.2,1.2 0 0 1 12.8,8.6 V 9.2 A 1.2,1.2 0 0 1 11.6,10.4 H 4.4 A 1.2,1.2 0 0 1 3.2,9.2 V 8.6 A 1.2,1.2 0 0 1 4.4,7.4 H 5.2 V 3.8 A 1.0,1.0 0 0 1 4.2,2.8 V 2.3 A 1.1,1.1 0 0 1 5.3,1.2 Z M 8,12.2 V 16.4"),
            Stroke = stroke,
            Fill = isPinned ? fill : Brushes.Transparent,
            StrokeThickness = isPinned ? 1.45 : 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(30)
        };
    }

    private double ComputeResponsiveCardWidth()
    {
        double panelW = CardsScrollViewer != null && CardsScrollViewer.ViewportWidth > 200
            ? CardsScrollViewer.ViewportWidth - 34
            : 820;
        const double gap = 16;
        const double minCardW = 248;
        const double maxCardW = 326;
        int cols = Math.Max(2, (int)Math.Floor(panelW / (minCardW + gap)));
        double exactW = Math.Floor((panelW - cols * gap) / cols);
        return Math.Clamp(exactW, minCardW, maxCardW);
    }

    private void CardsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) > 0.5 || Math.Abs(e.HorizontalChange) > 0.5)
            CloseActiveCardMenu();
    }

    private void CardsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WorkspaceView.Visibility != Visibility.Visible) return;
        double nextW = ComputeResponsiveCardWidth();
        if (Math.Abs(nextW - _lastRenderedCardWidth) >= 4)
        {
            _resizeRelayoutTimer.Stop();
            _resizeRelayoutTimer.Start();
        }
    }

    private static string AccentHex(string tag) => tag switch
    {
        "blue" => "#2F80ED",
        "purple" => "#8D33FF",
        "emerald" => "#10B981",
        _ => "#434AF9"
    };

    private void UpdateTabCounts()
    {
        int custom = _customProfiles.Count;
        int presets = _systemPresets.Count;
        TabAllText.Text = L10n.F("tab.all", custom + presets);
        TabCustomText.Text = L10n.F("tab.custom", custom);
        TabPresetText.Text = L10n.F("tab.preset", presets);
    }

    private void RenderHeroQuickButtons()
    {
        HeroQuickButtonsPanel.Children.Clear();
        var pinned = _customProfiles.Where(p => p.IsPinned).Take(3).ToList();
        if (pinned.Count == 0) pinned = _systemPresets.Take(3).ToList();

        HeroLeftBadge.Text = L10n.F("hero.leftBadge", pinned.Count);

        foreach (var prof in pinned)
        {
            bool isActive = prof.Id == _activeProfileId;
            var btn = new Button
            {
                Style = (Style)FindResource("HeroPillBtn"),
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(AccentHex(prof.AccentTag))),
                Margin = new Thickness(0, 0, 10, 6),
                Content = (isActive ? "● " : "") + prof.Name
            };
            btn.Click += (_, _) => ApplyProfile(prof);
            HeroQuickButtonsPanel.Children.Add(btn);
        }
    }

    private void RenderProfileCards()
    {
        CloseActiveCardMenu();
        CardsPanel.Children.Clear();
        string query = (SearchBox.Text ?? "").Trim();
        var all = AllProfiles;

        var filtered = all.Where(p =>
        {
            if (_activeTab == "preset" && p.Category != "preset") return false;
            if (_activeTab == "custom" && p.Category == "preset") return false;
            if (!string.IsNullOrEmpty(query))
            {
                return p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       p.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }).ToList();

        EmptyState.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FooterCountText.Text = L10n.F("footer.count", filtered.Count, all.Count);

        double cardW = ComputeResponsiveCardWidth();
        _lastRenderedCardWidth = cardW;

        foreach (var prof in filtered)
            CardsPanel.Children.Add(BuildProfileCard(prof, cardW));
    }

    private UIElement BuildProfileCard(DisplayProfile prof, double cardW = 256)
    {
        const double previewH = 132;
        bool isActive = prof.Id == _activeProfileId;
        bool isPreset = prof.Category == "preset";
        string accent = AccentHex(prof.AccentTag);
        double borderThick = isActive ? 2.0 : 1.0;
        double outerRadius = 10.0;
        double innerRadius = Math.Max(0, outerRadius - borderThick);
        double innerW = cardW - borderThick * 2;

        var cardBorder = new Border
        {
            Width = cardW,
            Margin = new Thickness(0, 0, 16, 16),
            CornerRadius = new CornerRadius(outerRadius),
            BorderThickness = new Thickness(borderThick)
        };
        cardBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        if (isActive)
            cardBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#434AF9"));
        else
            cardBorder.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

        var rootStack = new StackPanel();
        rootStack.SizeChanged += (_, ev) =>
        {
            var clip = new RectangleGeometry(new Rect(0, 0, ev.NewSize.Width, ev.NewSize.Height), innerRadius, innerRadius);
            clip.Freeze();
            rootStack.Clip = clip;
        };

        var previewGrid = new Grid { Height = previewH, ClipToBounds = true };
        previewGrid.SetResourceReference(Grid.BackgroundProperty, "CardPreviewBrush");

        var previewCanvas = new Canvas { Width = innerW, Height = previewH, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(prof.SystemAction))
            SaveProfileDialog.RenderSystemPresetDiagram(previewCanvas, prof.SystemAction, accent, innerW, previewH);
        else
            SaveProfileDialog.RenderMiniTopology(previewCanvas, prof.Paths, accent, innerW, previewH);
        previewGrid.Children.Add(previewCanvas);

        // Top-left badges (Pin thumbtack + optional Hotkey chip)
        var topLeftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0)
        };
        if (!isPreset && prof.IsPinned)
        {
            var amberBrush = ThemeService.FrozenBrush("#F59E0B");
            var pinBadge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6.5, 4, 6.5, 4),
                Margin = new Thickness(0, 0, 5, 0)
            };
            pinBadge.SetResourceReference(Border.BackgroundProperty, "PillOverlayBgBrush");
            pinBadge.Child = CreatePushpinIcon(isPinned: true, size: 11.5, stroke: amberBrush, fill: amberBrush);
            topLeftStack.Children.Add(pinBadge);
        }
        if (!isPreset && prof.HotkeyVk != 0)
        {
            var hkBadge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(7, 2.5, 7, 2.5)
            };
            hkBadge.SetResourceReference(Border.BackgroundProperty, "PillOverlayBgBrush");
            var hkTxt = new TextBlock
            {
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold
            };
            hkTxt.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
            WindowPlacementService.PopulateHotkeyTextBlock(hkTxt, prof.HotkeyMods, prof.HotkeyVk);
            hkBadge.Child = hkTxt;
            topLeftStack.Children.Add(hkBadge);
        }
        if (topLeftStack.Children.Count > 0)
            previewGrid.Children.Add(topLeftStack);

        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0)
        };
        statusPill.SetResourceReference(Border.BackgroundProperty, "PillOverlayBgBrush");
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pillStack.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(isActive ? Color.FromRgb(16, 185, 129) : (Color)ColorConverter.ConvertFromString(accent)),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        pillStack.Children.Add(new TextBlock
        {
            Text = isActive ? L10n.T("card.active") : (isPreset ? L10n.T("card.preset") : L10n.T("card.custom")),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = isActive
                ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
                : (Brush)FindResource("TextPrimaryBrush")
        });
        statusPill.Child = pillStack;
        previewGrid.Children.Add(statusPill);

        // Bottom-left linked brightness/color badge
        if (!isPreset && prof.IncludeBrightnessAndColor)
        {
            var mediaBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(165, 67, 74, 249)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2.5, 6, 2.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 0, 0, 8)
            };
            mediaBadge.Child = new TextBlock { Text = "☀ " + L10n.T("card.linkedMedia"), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            previewGrid.Children.Add(mediaBadge);
        }

        string statStr;
        if (!string.IsNullOrEmpty(prof.SystemAction))
        {
            statStr = L10n.T("card.systemDynamic");
        }
        else
        {
            int srcCount = prof.Paths.Select(p => $"{p.SourceAdapterPath}:{p.SourceId}").Distinct().Count();
            double maxHz = prof.Paths.Count > 0 ? prof.Paths.Max(p => p.RefreshHz) : 60;
            bool hasHdr = prof.Paths.Any(p => p.HdrEnabled);
            string outTxt = prof.Paths.Count > srcCount ? L10n.F("card.outputs", prof.Paths.Count) : "";
            statStr = L10n.F("card.stats", srcCount, outTxt, $"{maxHz:0}", hasHdr ? " · HDR" : "");
        }

        var statBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 8, 8)
        };
        statBadge.Child = new TextBlock { Text = statStr, FontSize = 10.5, Foreground = Brushes.White };
        previewGrid.Children.Add(statBadge);

        var hoverOverlay = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(204, 15, 23, 42)),
            Opacity = 0,
            IsHitTestVisible = false
        };

        var overlayBtns = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Orientation = Orientation.Horizontal
        };

        var applyBtn = new Button
        {
            Content = isActive ? L10n.T("card.reapply") : L10n.T("card.apply"),
            Style = (Style)FindResource("PrimaryBtn"),
            Padding = new Thickness(14, 7, 14, 7),
            FontSize = 12.5,
            Margin = new Thickness(0, 0, isPreset ? 0 : 8, 0)
        };
        applyBtn.Click += (_, _) => ApplyProfile(prof);
        overlayBtns.Children.Add(applyBtn);

        if (!isPreset)
        {
            var updateBtn = new Button
            {
                Content = L10n.T("card.update"),
                Style = (Style)FindResource("OverlayGhostBtn")
            };
            updateBtn.Click += (_, _) => UpdateProfileSnapshot(prof);
            overlayBtns.Children.Add(updateBtn);
        }
        hoverOverlay.Children.Add(overlayBtns);

        if (!isPreset)
        {
            var delBtn = new Button
            {
                Style = (Style)FindResource("OverlayDangerIconBtn"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 8, 0, 0),
                ToolTip = L10n.T("card.deleteTip"),
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 1.5,1.5 L 9.5,9.5 M 9.5,1.5 L 1.5,9.5"),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform
                }
            };
            delBtn.Click += (_, _) => DeleteProfile(prof);
            hoverOverlay.Children.Add(delBtn);

            var pinAccent = ThemeService.FrozenBrush("#FBBF24");
            var pinPath = CreatePushpinIcon(
                isPinned: prof.IsPinned,
                size: 13.5,
                stroke: prof.IsPinned ? pinAccent : Brushes.White,
                fill: prof.IsPinned ? pinAccent : Brushes.Transparent);
            var pinBtn = new Button
            {
                Style = (Style)FindResource("OverlayIconBtn"),
                Background = prof.IsPinned
                    ? new SolidColorBrush(Color.FromArgb(65, 245, 158, 11))
                    : new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
                BorderBrush = prof.IsPinned
                    ? new SolidColorBrush(Color.FromArgb(165, 251, 191, 36))
                    : new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0),
                ToolTip = prof.IsPinned ? L10n.T("card.unpinTip") : L10n.T("card.pinTip"),
                Content = pinPath
            };
            pinBtn.Click += (_, _) => TogglePinProfile(prof);
            hoverOverlay.Children.Add(pinBtn);
        }

        previewGrid.Children.Add(hoverOverlay);
        cardBorder.MouseEnter += (_, _) =>
        {
            hoverOverlay.IsHitTestVisible = true;
            hoverOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            statusPill.Visibility = Visibility.Hidden;
            topLeftStack.Visibility = Visibility.Hidden;
            if (!isActive) cardBorder.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");
        };
        cardBorder.MouseLeave += (_, _) =>
        {
            hoverOverlay.IsHitTestVisible = false;
            hoverOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
            statusPill.Visibility = Visibility.Visible;
            topLeftStack.Visibility = Visibility.Visible;
            if (!isActive) cardBorder.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        };
        previewGrid.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) ApplyProfile(prof); };

        rootStack.Children.Add(previewGrid);

        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 10, 12, 11)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        var fStack = new StackPanel();

        var titleGrid = new Grid();
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = prof.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(titleText, 0);
        titleGrid.Children.Add(titleText);

        if (!isPreset)
        {
            var dotsStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            for (int d = 0; d < 3; d++)
            {
                var dot = new Ellipse
                {
                    Width = 3.2,
                    Height = 3.2,
                    Margin = new Thickness(d == 0 ? 0 : 2.6, 0, 0, 0)
                };
                dot.SetResourceReference(Shape.FillProperty, "TextMutedBrush");
                dotsStack.Children.Add(dot);
            }

            var moreBtn = new Button
            {
                Style = (Style)FindResource("GhostBtn"),
                Width = 26,
                Height = 24,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, -2, 0),
                ToolTip = L10n.T("card.moreTip"),
                Content = dotsStack
            };
            moreBtn.Click += (_, e) =>
            {
                e.Handled = true;
                OpenCardMoreMenu(moreBtn, prof);
            };
            Grid.SetColumn(moreBtn, 1);
            titleGrid.Children.Add(moreBtn);
        }
        fStack.Children.Add(titleGrid);

        var subText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(prof.Subtitle) ? L10n.T("card.defaultSub") : prof.Subtitle,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 8)
        };
        subText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        fStack.Children.Add(subText);

        var metaGrid = new Grid();
        var updText = new TextBlock
        {
            Text = isPreset ? L10n.T("card.systemDynamic") : L10n.F("card.updated", prof.UpdatedAt),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        updText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        metaGrid.Children.Add(updText);

        if (isActive)
        {
            var activeLabel = new TextBlock
            {
                Text = L10n.T("card.inUse"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeService.FrozenBrush("#10B981"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            metaGrid.Children.Add(activeLabel);
        }
        fStack.Children.Add(metaGrid);

        footer.Child = fStack;
        rootStack.Children.Add(footer);
        cardBorder.Child = rootStack;
        return cardBorder;
    }

    private void OpenCardMoreMenu(Button anchorBtn, DisplayProfile prof)
    {
        // Guard against immediate reopen when user clicks the same "..." button to dismiss an open menu
        if (_lastClosedCardMenuBtn == anchorBtn && (DateTime.UtcNow - _lastClosedCardMenuUtc).TotalMilliseconds < 220)
        {
            _lastClosedCardMenuBtn = null;
            return;
        }

        CloseActiveCardMenu();

        var menuList = new StackPanel();

        // Edit option inside the dropdown menu
        var editRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var editIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 11.2,1.8 L 14.2,4.8 L 5.2,13.8 L 1.8,14.2 L 2.2,10.8 Z M 9.4,3.6 L 12.4,6.6"),
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        };
        editIcon.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        editRow.Children.Add(editIcon);
        editRow.Children.Add(new TextBlock
        {
            Text = L10n.T("card.edit"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });

        var editItemBtn = new Button
        {
            Style = (Style)FindResource("CardPopupMenuItemBtn"),
            Content = editRow
        };
        menuList.Children.Add(editItemBtn);

        // Subtle hairline divider between Edit and Delete
        var menuDivider = new Border
        {
            Height = 1,
            Margin = new Thickness(4, 3, 4, 3)
        };
        menuDivider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        menuList.Children.Add(menuDivider);

        // Delete option below Edit
        var dangerBrush = ThemeService.FrozenBrush(ThemeService.IsDarkActive ? "#F87171" : "#EF4444");
        var delRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var delIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 2.5,4 H 13.5 M 5.5,4 V 2.6 A 1,1 0 0 1 6.5,1.6 H 9.5 A 1,1 0 0 1 10.5,2.6 V 4 M 4,4 L 4.7,13.2 A 1.2,1.2 0 0 0 5.9,14.3 H 10.1 A 1.2,1.2 0 0 0 11.3,13.2 L 12,4 M 6.7,7 V 11.4 M 9.3,7 V 11.4"),
            Stroke = dangerBrush,
            StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        };
        delRow.Children.Add(delIcon);
        delRow.Children.Add(new TextBlock
        {
            Text = L10n.T("card.delete"),
            FontSize = 13,
            Foreground = dangerBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var deleteItemBtn = new Button
        {
            Style = (Style)FindResource("CardPopupDangerItemBtn"),
            Content = delRow
        };
        menuList.Children.Add(deleteItemBtn);

        var menuTranslate = new TranslateTransform(0, -4);
        var menuCard = new Border
        {
            MinWidth = 126,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Opacity = 0,
            RenderTransform = menuTranslate,
            Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = ThemeService.IsDarkActive ? 0.42 : 0.16,
                Color = Colors.Black
            },
            Child = menuList
        };
        menuCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        menuCard.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var popupWrapper = new Border
        {
            Padding = new Thickness(10),
            Background = Brushes.Transparent,
            Child = menuCard
        };

        var popup = new Popup
        {
            PlacementTarget = anchorBtn,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = -110,
            VerticalOffset = -4,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
            StaysOpen = false,
            Child = popupWrapper
        };

        editItemBtn.Click += (_, _) =>
        {
            popup.IsOpen = false;
            RenameProfile(prof);
        };

        deleteItemBtn.Click += (_, _) =>
        {
            popup.IsOpen = false;
            DeleteProfile(prof);
        };

        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeCardMenuPopup, popup))
                _activeCardMenuPopup = null;
            _lastClosedCardMenuBtn = anchorBtn;
            _lastClosedCardMenuUtc = DateTime.UtcNow;
        };

        _activeCardMenuPopup = popup;
        popup.IsOpen = true;

        var dur = TimeSpan.FromMilliseconds(130);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        menuCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        menuTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, 0, dur) { EasingFunction = ease });
    }

    // ==================== PROFILE ACTIONS (WITH 15s ROLLBACK + BRIGHTNESS/ICM LINKAGE) ====================
    internal static List<string> FilterImportedHotkeys(List<DisplayProfile> imported, Func<uint, uint, bool> conflicts)
    {
        var seen = new HashSet<(uint Mods, uint Vk)>();
        var unbound = new List<string>();
        foreach (var item in imported.Where(p => p.HotkeyVk != 0))
        {
            uint mods = item.HotkeyMods, vk = item.HotkeyVk;
            if (vk <= 254 && (mods & ~15u) == 0 &&
                WindowPlacementService.IsValidGlobalHotkey(mods, KeyInterop.KeyFromVirtualKey((int)vk)) &&
                !conflicts(mods, vk) && seen.Add((mods, vk))) continue;
            unbound.Add(item.Name);
            item.HotkeyVk = item.HotkeyMods = 0;
        }
        return unbound;
    }

    private DisplaySwitch? _pendingSwitch;

    private async void ApplyProfile(DisplayProfile prof)
    {
        if (_isApplyingProfile) return;
        _isApplyingProfile = true;
        DisplayLease? lease = null;
        var mediaGate = new object();
        List<SavedPath>? snapshot = null;
        var issues = new List<string>();
        bool reverted = false;
        Exception? failure = null;

        void Restore()
        {
            var errors = new List<string>();
            try { DisplayEngine.ApplyLayout(snapshot!, requireAll: true); }
            catch (DisplayEngine.PartialDisplayException ex) { errors.Add(ex.Message); }
            if (prof.IncludeBrightnessAndColor)
            {
                lock (mediaGate)
                    errors.AddRange(MonitorControlService.ApplySavedBrightnessAndColor(snapshot!).Issues);
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors));
        }

        try
        {
            lease = new DisplayLease();
            if (L10n.Settings.ConfirmDisplaySwitch)
            {
                snapshot = await Task.Run(() =>
                {
                    var paths = DisplayEngine.CaptureCurrentLayout();
                    if (prof.IncludeBrightnessAndColor)
                        MonitorControlService.CaptureBrightnessAndColorIntoPaths(paths);
                    return paths;
                });
                if (snapshot.Count == 0)
                    throw new InvalidOperationException(L10n.IsEnglish ? "Cannot capture the original layout." : "无法获取原始布局，已停止切换。");
                _pendingSwitch = new DisplaySwitch(Restore, TimeProvider.System);
            }
            if (_exitAfterDisplaySwitch) return;
            var change = _pendingSwitch;
            _suppressDisplayChangeUntilUtc = DateTime.UtcNow.AddSeconds(3);
            try
            {
                string msg = await Task.Run(() => DisplayEngine.ApplyProfile(prof,
                    change == null ? null : change.Commit, () => change?.Cancelled == true));
                ProfileStore.Log($"[GUI Apply] {prof.Name}: {msg}");
            }
            catch (DisplayEngine.PartialDisplayException ex) { issues.Add(ex.Message); }

            int applied = 0;
            if (prof.IncludeBrightnessAndColor && prof.Paths.Count > 0 && change?.Cancelled != true)
            {
                await Task.Delay(550);
                var media = await Task.Run(() =>
                {
                    lock (mediaGate)
                        return MonitorControlService.ApplySavedBrightnessAndColor(prof.Paths, () => change?.Cancelled == true);
                });
                applied = media.Applied;
                issues.AddRange(media.Issues);
            }
            if (change != null)
            {
                if (!change.Cancelled && change.Remaining > 0)
                {
                    var dialog = new ConfirmSwitchDialog(prof.Name, change, this);
                    if (IsVisible && WindowState != WindowState.Minimized) dialog.Owner = this;
                    reverted = dialog.ShowDialog() != true;
                }
                else reverted = true;
            }
            if (!reverted && issues.Count == 0)
                ShowToast(L10n.F("toast.applied", prof.Name) + (applied > 0
                    ? (L10n.IsEnglish ? $" · {applied} monitor settings" : $" · 已同步 {applied} 项显示器设置") : ""));
        }
        catch (Exception ex) { failure = ex; }
        finally
        {
            try
            {
                if ((failure != null || reverted || _pendingSwitch?.Cancelled == true) && _pendingSwitch != null)
                {
                    try { await _pendingSwitch.Revert(); }
                    catch (Exception ex)
                    {
                        Exception? problem = ex;
                        ProfileStore.Log($"[Rollback] {ex.Message}");
                        while (AppDialog.Confirm(this, L10n.T("dlg.errorTitle"),
                            (L10n.IsEnglish ? "Restore incomplete. Retry?\n" : "恢复未完成，是否重试？\n") + problem.Message))
                        {
                            try { await Task.Run(Restore); problem = null; break; }
                            catch (Exception retry) { problem = retry; }
                        }
                        if (problem != null) { failure = problem; reverted = false; }
                    }
                }
                if (failure != null)
                {
                    ProfileStore.Log($"[GUI Apply ERROR] {failure.Message}");
                    AppDialog.Alert(this, L10n.T("dlg.errorTitle"), failure.Message, AppDialogKind.Error);
                }
                else if (reverted) ShowToast(L10n.T("toast.reverted"));
                else if (issues.Count > 0)
                {
                    ProfileStore.Log("[Partial] " + string.Join("; ", issues));
                    AppDialog.Alert(this, L10n.IsEnglish ? "Partially applied" : "部分设置未生效",
                        string.Join(Environment.NewLine, issues), AppDialogKind.Warning);
                }
                InvalidateMonitorCache();
                RefreshAll();
                if (MonitorsView.Visibility != Visibility.Visible) _ = PrewarmMonitorCacheAsync(300);
            }
            finally
            {
                _pendingSwitch?.Dispose();
                _pendingSwitch = null;
                lease?.Dispose();
                _isApplyingProfile = false;
                if (_exitAfterDisplaySwitch) ExitApplication();
            }
        }
    }

    // Persist the proposed list first so failed writes never leave phantom edits in the UI.
    private bool CommitProfiles(List<DisplayProfile> next)
    {
        try
        {
            ProfileStore.SaveCustomProfiles(next);
            _customProfiles = next;
            return true;
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
            return false;
        }
    }

    private bool CommitEdit(DisplayProfile original, DisplayProfile edited)
    {
        var next = _customProfiles.ToList();
        int index = next.IndexOf(original);
        if (index < 0) return false; // Deleted or changed while hardware was being queried.
        next[index] = edited;
        return CommitProfiles(next);
    }

    private void TogglePinProfile(DisplayProfile prof)
    {
        if (!prof.IsPinned && _customProfiles.Count(p => p.IsPinned) >= 3)
        {
            ShowToast(L10n.T("toast.pinLimit"));
            return;
        }
        var edited = prof.CopyForEdit();
        edited.IsPinned = !prof.IsPinned;
        if (!CommitEdit(prof, edited)) return;
        RefreshAll();
        ShowToast(L10n.F(edited.IsPinned ? "toast.pinned" : "toast.unpinned", prof.Name));
    }

    private async void SaveCurrent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var currentPaths = DisplayEngine.CaptureCurrentLayout();
            bool hasHdr = currentPaths.Any(p => p.HdrEnabled);
            string autoSub = string.Join(" + ", currentPaths.Select(p =>
                string.IsNullOrWhiteSpace(p.MonitorName) ? "Display" : p.MonitorName).Distinct())
                + (hasHdr ? " · HDR" : "");
            string defaultName = L10n.IsEnglish
                ? $"My Layout {_customProfiles.Count + 1}"
                : $"我的布局 {_customProfiles.Count + 1}";

            bool canPinByDefault = _customProfiles.Count(p => p.IsPinned) < 3;
            var dlg = new SaveProfileDialog(
                currentPaths,
                defaultName,
                autoSub,
                "indigo",
                initialPinned: canPinByDefault,
                isRenameMode: false,
                initialIncludeBrightColor: false,
                hotkeyConflictChecker: (m, vk) => FindInternalHotkeyConflict(m, vk))
            { Owner = this };

            if (dlg.ShowDialog() == true)
            {
                if (dlg.IncludeBrightnessAndColor)
                {
                    await Task.Run(() => MonitorControlService.CaptureBrightnessAndColorIntoPaths(currentPaths));
                }

                string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                bool wantPin = dlg.PinToHero && _customProfiles.Count(p => p.IsPinned) < 3;
                var newProf = new DisplayProfile
                {
                    Id = "custom-" + Guid.NewGuid().ToString("N")[..8],
                    Name = dlg.ProfileName,
                    Subtitle = string.IsNullOrWhiteSpace(dlg.ProfileSubtitle) ? autoSub : dlg.ProfileSubtitle,
                    Category = "custom",
                    IsPinned = wantPin,
                    IncludeBrightnessAndColor = dlg.IncludeBrightnessAndColor,
                    HotkeyMods = dlg.HotkeyMods,
                    HotkeyVk = dlg.HotkeyVk,
                    AccentTag = dlg.SelectedAccent,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Paths = currentPaths
                };
                if (!CommitProfiles(_customProfiles.Append(newProf).ToList())) return;
                RegisterAllGlobalHotkeys(showConflictToast: true);
                ProfileStore.Log($"[GUI Save] Saved '{newProf.Name}' ({currentPaths.Count} paths, brightColor={newProf.IncludeBrightnessAndColor})");
                RefreshAll();
                ShowToast(L10n.F("toast.saved", newProf.Name));
            }
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
        }
    }

    private async void UpdateProfileSnapshot(DisplayProfile prof)
    {
        if (!AppDialog.Confirm(this, L10n.T("confirm.updateTitle"), L10n.F("confirm.update", prof.Name), L10n.T("confirm.updateBtn")))
            return;

        try
        {
            var fresh = DisplayEngine.CaptureCurrentLayout();
            if (prof.IncludeBrightnessAndColor)
                await Task.Run(() => MonitorControlService.CaptureBrightnessAndColorIntoPaths(fresh));

            var original = prof;
            prof = original.CopyForEdit();
            prof.Paths = fresh;
            prof.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            if (!CommitEdit(original, prof)) return;
            ProfileStore.Log($"[GUI Update] Updated '{prof.Name}' ({prof.Paths.Count} paths)");
            RefreshAll();
            ShowToast(L10n.F("toast.updated", prof.Name));
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
        }
    }

    private async void RenameProfile(DisplayProfile prof)
    {
        var dlg = new SaveProfileDialog(
            null,
            prof.Name,
            prof.Subtitle,
            prof.AccentTag,
            initialPinned: prof.IsPinned,
            isRenameMode: true,
            initialIncludeBrightColor: prof.IncludeBrightnessAndColor,
            initialHotkeyMods: prof.HotkeyMods,
            initialHotkeyVk: prof.HotkeyVk,
            hotkeyConflictChecker: (m, vk) => FindInternalHotkeyConflict(m, vk, excludeProfileId: prof.Id))
        { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            var original = prof;
            prof = original.CopyForEdit();
            try
            {
                bool newlyEnabledBrightColor = dlg.IncludeBrightnessAndColor && !prof.IncludeBrightnessAndColor;
                prof.Name = dlg.ProfileName;
                prof.Subtitle = dlg.ProfileSubtitle;
                prof.AccentTag = dlg.SelectedAccent;
                prof.IncludeBrightnessAndColor = dlg.IncludeBrightnessAndColor;
                prof.HotkeyMods = dlg.HotkeyMods;
                prof.HotkeyVk = dlg.HotkeyVk;

                if (newlyEnabledBrightColor && prof.Paths.Count > 0)
                {
                    await Task.Run(() => MonitorControlService.CaptureBrightnessAndColorIntoPaths(prof.Paths));
                }

                if (dlg.PinToHero && !prof.IsPinned && _customProfiles.Count(p => p.IsPinned) >= 3)
                    ShowToast(L10n.T("toast.pinLimit"));
                else
                    prof.IsPinned = dlg.PinToHero;

                prof.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                if (!CommitEdit(original, prof)) return;
            }
            catch (Exception ex)
            {
                AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
                return;
            }
            RegisterAllGlobalHotkeys(showConflictToast: true);
            RefreshAll();
            ShowToast(L10n.F("toast.renamed", prof.Name));
        }
    }

    private void DeleteProfile(DisplayProfile prof)
    {
        if (!AppDialog.Confirm(this, L10n.T("confirm.deleteTitle"), L10n.F("confirm.delete", prof.Name), L10n.T("confirm.deleteBtn"), isDanger: true))
            return;

        var next = _customProfiles.ToList();
        if (!next.Remove(prof) || !CommitProfiles(next)) return;
        RegisterAllGlobalHotkeys(showConflictToast: false);
        ProfileStore.Log($"[GUI Delete] Deleted '{prof.Name}'");
        RefreshAll();
        ShowToast(L10n.F("toast.deleted", prof.Name));
    }

    private void ExportProfiles_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new SaveFileDialog
        {
            FileName = $"displaydeck-profiles-{DateTime.Now:yyyyMMdd}.json",
            Filter = "JSON Files (*.json)|*.json"
        };
        if (sfd.ShowDialog() == true)
        {
            try
            {
                ProfileStore.ExportToFile(_customProfiles, sfd.FileName);
                ShowToast(L10n.F("toast.exported", System.IO.Path.GetFileName(sfd.FileName)));
            }
            catch (Exception ex)
            {
                AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
            }
        }
    }

    private void ImportProfiles_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog { Filter = "JSON Files (*.json)|*.json" };
        if (ofd.ShowDialog() == true)
        {
            try
            {
                var imported = ProfileStore.ImportFromFile(ofd.FileName);
                int added = 0;
                var unbound = FilterImportedHotkeys(imported, (mods, key) => FindInternalHotkeyConflict(mods, key) != null);
                foreach (var item in imported)
                {
                    item.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
                    item.Category = "custom";
                    item.IsPinned = false;
                    added++;
                }
                var merged = _customProfiles.Concat(imported).ToList();
                if (!CommitProfiles(merged)) return;
                RegisterAllGlobalHotkeys(showConflictToast: false);
                RefreshAll();
                ShowToast(L10n.F("toast.imported", added));
                unbound.AddRange(imported.Where(p => p.HotkeyVk != 0 && !_hotkeyIdToProfileId.ContainsValue(p.Id))
                    .Select(p => p.Name));
                if (unbound.Count > 0)
                    AppDialog.Alert(this, L10n.IsEnglish ? "Unassigned shortcuts" : "以下配置的快捷键未绑定",
                        string.Join(Environment.NewLine, unbound), AppDialogKind.Warning);
            }
            catch (Exception ex)
            {
                AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
            }
        }
    }

    private void CreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            string exePath = Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "DisplayDeck.exe");
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string lnkPath = System.IO.Path.Combine(desktop, "DisplayDeck.lnk");

            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("WScript.Shell COM class is unavailable.");
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Failed to create WScript.Shell instance.");
            shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [lnkPath])
                ?? throw new InvalidOperationException("Failed to create shortcut object.");

            var scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, [exePath]);
            scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, [System.IO.Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory]);
            scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, [$"{exePath},0"]);
            scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);

            ShowToast(L10n.T("toast.shortcutOk"));
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, L10n.T("dlg.errorTitle"), ex.Message, AppDialogKind.Error);
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut))
                try { Marshal.FinalReleaseComObject(shortcut); } catch { }
            if (shell != null && Marshal.IsComObject(shell))
                try { Marshal.FinalReleaseComObject(shell); } catch { }
        }
    }

    // ==================== TABS & SEARCH ====================
    private void SetActiveTab(string tab)
    {
        _activeTab = tab;
        SetTabVisual(TabAllText, TabAllBar, tab == "all");
        SetTabVisual(TabCustomText, TabCustomBar, tab == "custom");
        SetTabVisual(TabPresetText, TabPresetBar, tab == "preset");
        RenderProfileCards();
    }

    private void SetTabVisual(TextBlock txt, Border bar, bool active)
    {
        txt.SetResourceReference(TextBlock.ForegroundProperty, active ? "TextPrimaryBrush" : "TextSecondaryBrush");
        txt.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;

        bar.RenderTransformOrigin = new Point(0.5, 0.5);
        if (bar.RenderTransform is not ScaleTransform barScale)
        {
            barScale = new ScaleTransform(active ? 1.0 : 0.55, 1.0);
            bar.RenderTransform = barScale;
        }

        var dur = TimeSpan.FromMilliseconds(165);
        if (active)
        {
            double fromOpacity = bar.Visibility == Visibility.Visible ? bar.Opacity : 0.0;
            double fromScale = bar.Visibility == Visibility.Visible ? barScale.ScaleX : 0.55;
            bar.Visibility = Visibility.Visible;
            bar.BeginAnimation(OpacityProperty, new DoubleAnimation(fromOpacity, 1.0, dur) { EasingFunction = AnimationHelper.EaseInOut });
            barScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = AnimationHelper.EaseInOut });
        }
        else if (bar.Visibility == Visibility.Visible)
        {
            var fade = new DoubleAnimation(bar.Opacity, 0.0, dur) { EasingFunction = AnimationHelper.EaseInOut };
            fade.Completed += (_, _) =>
            {
                if (bar.Opacity < 0.02) bar.Visibility = Visibility.Hidden;
            };
            bar.BeginAnimation(OpacityProperty, fade);
            barScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(barScale.ScaleX, 0.55, dur) { EasingFunction = AnimationHelper.EaseInOut });
        }
    }

    private void TabAll_Click(object sender, MouseButtonEventArgs e) => SetActiveTab("all");
    private void TabCustom_Click(object sender, MouseButtonEventArgs e) => SetActiveTab("custom");
    private void TabPreset_Click(object sender, MouseButtonEventArgs e) => SetActiveTab("preset");

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RenderProfileCards();
    }
}
