using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DisplayDeck.Models;
using DisplayDeck.Services;

namespace DisplayDeck;

public partial class MainWindow
{
    private void UpdateMinimalFadeBrushes()
    {
        var c = ThemeService.GetCanvasColor();
        var cFull = Color.FromArgb(255, c.R, c.G, c.B);
        var cMid = Color.FromArgb(185, c.R, c.G, c.B);
        var cZero = Color.FromArgb(0, c.R, c.G, c.B);

        var leftGrad = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        leftGrad.GradientStops.Add(new GradientStop(cFull, 0.0));
        leftGrad.GradientStops.Add(new GradientStop(cMid, 0.45));
        leftGrad.GradientStops.Add(new GradientStop(cZero, 1.0));
        leftGrad.Freeze();
        MinimalFadeLeft.Background = leftGrad;

        var rightGrad = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        rightGrad.GradientStops.Add(new GradientStop(cZero, 0.0));
        rightGrad.GradientStops.Add(new GradientStop(cMid, 0.55));
        rightGrad.GradientStops.Add(new GradientStop(cFull, 1.0));
        rightGrad.Freeze();
        MinimalFadeRight.Background = rightGrad;
    }

    private void UpdateMinimalFadeEdges()
    {
        if (!IsMinimalMode || MinimalView.Visibility != Visibility.Visible) return;
        double scrollable = MinimalScrollViewer.ScrollableWidth;
        double offset = MinimalScrollViewer.HorizontalOffset;
        MinimalFadeLeft.Visibility = (scrollable > 2 && offset > 2) ? Visibility.Visible : Visibility.Collapsed;
        MinimalFadeRight.Visibility = (scrollable > 2 && offset < scrollable - 2) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MinimalScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (MinimalScrollViewer.ScrollableWidth <= 0) return;
        if (!_scrollAnimTimer.IsEnabled) _targetScrollOffset = MinimalScrollViewer.HorizontalOffset;

        double step = -e.Delta * 1.15;
        _targetScrollOffset = Math.Clamp(_targetScrollOffset + step, 0, MinimalScrollViewer.ScrollableWidth);
        _scrollAnimTimer.Start();
        e.Handled = true;
    }

    private void MinimalScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateMinimalFadeEdges();

    private void MinimalScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsMinimalMode || MinimalView.Visibility != Visibility.Visible) return;
        if (Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 4 || Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 8)
        {
            _resizeRelayoutTimer.Stop();
            _resizeRelayoutTimer.Start();
        }
        else
        {
            UpdateMinimalFadeEdges();
        }
    }

    private void RenderMinimalCards(bool animateEntrance = false)
    {
        MinimalCardsStrip.Children.Clear();
        UpdateMinimalFadeBrushes();

        double availW = MinimalView.ActualWidth > 200 ? MinimalView.ActualWidth - 16 : 900;
        double availH = MinimalView.ActualHeight > 200 ? MinimalView.ActualHeight - 16 : 620;
        double cardW = availW < 420
            ? Math.Clamp(availW - 24, 264, 310)
            : availW >= 1200
                ? Math.Clamp(availW * 0.21, 276, 324)
                : Math.Clamp(availW * 0.28, 264, 304);
        double cardH = availH >= 820
            ? Math.Clamp(availH * 0.68, 520, 740)
            : Math.Clamp(availH, 440, 680);
        MinimalFadeLeft.Width = MinimalFadeRight.Width = availW < 460 ? 28 : 56;
        MinimalCardsStrip.HorizontalAlignment = HorizontalAlignment.Center;
        MinimalCardsStrip.VerticalAlignment = availH > cardH + 12 ? VerticalAlignment.Center : VerticalAlignment.Stretch;

        int idx = 0;
        foreach (var prof in _customProfiles)
        {
            var card = BuildMinimalVerticalCard(prof, cardW, cardH);
            if (animateEntrance && card is FrameworkElement fe) AnimationHelper.AnimateMinimalCardIn(fe, idx++);
            MinimalCardsStrip.Children.Add(card);
        }

        var addCard = BuildMinimalAddCard(cardW, cardH);
        if (animateEntrance && addCard is FrameworkElement afe) AnimationHelper.AnimateMinimalCardIn(afe, idx);
        MinimalCardsStrip.Children.Add(addCard);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateMinimalFadeEdges));
    }

    private UIElement BuildMinimalVerticalCard(DisplayProfile prof, double cardW, double cardH)
    {
        bool isActive = prof.Id == _activeProfileId;
        string accent = AccentHex(prof.AccentTag);
        double borderThick = isActive ? 2.0 : 1.0;
        double outerRadius = 12.0;
        double innerRadius = Math.Max(0, outerRadius - borderThick);
        double innerW = cardW - borderThick * 2;
        double innerH = cardH - borderThick * 2;
        double previewH = Math.Max(168, Math.Min(220, innerH * 0.36));

        var card = new Border
        {
            Width = cardW,
            Height = cardH,
            Margin = new Thickness(0, 0, 16, 0),
            CornerRadius = new CornerRadius(outerRadius),
            BorderThickness = new Thickness(borderThick),
            Cursor = Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        if (isActive)
            card.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#434AF9"));
        else
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var grid = new Grid
        {
            Clip = new RectangleGeometry(new Rect(0, 0, innerW, innerH), innerRadius, innerRadius)
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(previewH) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var previewGrid = new Grid { Height = previewH, ClipToBounds = true };
        previewGrid.SetResourceReference(Grid.BackgroundProperty, "CardPreviewBrush");

        var canvas = new Canvas { Width = innerW, Height = previewH, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        SaveProfileDialog.RenderMiniTopology(canvas, prof.Paths, accent, innerW, previewH, topPad: 32, bottomPad: 32, sidePad: 16);
        previewGrid.Children.Add(canvas);

        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3.5, 9, 3.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0)
        };
        statusPill.SetResourceReference(Border.BackgroundProperty, "PillOverlayBgBrush");
        var ps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ps.Children.Add(new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = new SolidColorBrush(isActive ? Color.FromRgb(16, 185, 129) : (Color)ColorConverter.ConvertFromString(accent)),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        ps.Children.Add(new TextBlock
        {
            Text = isActive ? L10n.T("card.active") : L10n.T("card.custom"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = isActive
                ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
                : (Brush)FindResource("TextPrimaryBrush")
        });
        statusPill.Child = ps;
        previewGrid.Children.Add(statusPill);

        var hoverTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 10, 0, 0),
            Opacity = 0,
            IsHitTestVisible = false
        };

        Button MakeMiniAction(string pathData, string tip, bool danger, RoutedEventHandler handler)
        {
            var b = new Button
            {
                Style = (Style)FindResource(danger ? "OverlayDangerIconBtn" : "OverlayIconBtn"),
                ToolTip = tip,
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(175, 15, 23, 42)),
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(pathData),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 12,
                    Height = 12,
                    Stretch = Stretch.Uniform
                }
            };
            b.Click += (s, ev) => { ev.Handled = true; handler(s, ev); };
            return b;
        }

        hoverTools.Children.Add(MakeMiniAction("M 11,1.5 L 14.5,5 L 5,14.5 H 1.5 V 11 Z", L10n.T("card.renameTip"), false, (_, _) => RenameProfile(prof)));
        hoverTools.Children.Add(MakeMiniAction("M 13.5,8 A 5.5,5.5 0 1 1 11.8,4 M 12,1.5 V 4.5 H 9", L10n.T("card.update"), false, (_, _) => UpdateProfileSnapshot(prof)));
        hoverTools.Children.Add(MakeMiniAction("M 2,2 L 10,10 M 10,2 L 2,10", L10n.T("card.deleteTip"), true, (_, _) => DeleteProfile(prof)));
        previewGrid.Children.Add(hoverTools);

        card.MouseEnter += (_, _) =>
        {
            hoverTools.IsHitTestVisible = true;
            hoverTools.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(130)));
            if (!isActive) card.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");
        };
        card.MouseLeave += (_, _) =>
        {
            hoverTools.IsHitTestVisible = false;
            hoverTools.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
            if (!isActive) card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        };

        if (prof.IncludeBrightnessAndColor)
        {
            var mediaBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(175, 67, 74, 249)),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3, 7, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10, 0, 0, 10)
            };
            mediaBadge.Child = new TextBlock { Text = "☀ " + L10n.T("card.linkedMedia"), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            previewGrid.Children.Add(mediaBadge);
        }

        int srcCount = prof.Paths.Select(p => $"{p.SourceAdapterPath}:{p.SourceId}").Distinct().Count();
        double maxHz = prof.Paths.Count > 0 ? prof.Paths.Max(p => p.RefreshHz) : 60;
        bool hasHdr = prof.Paths.Any(p => p.HdrEnabled);
        string outTxt = prof.Paths.Count > srcCount ? L10n.F("card.outputs", prof.Paths.Count) : "";
        var statBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 10, 10)
        };
        statBadge.Child = new TextBlock
        {
            Text = L10n.F("card.stats", srcCount, outTxt, $"{maxHz:0}", hasHdr ? " · HDR" : ""),
            FontSize = 11,
            Foreground = Brushes.White
        };
        previewGrid.Children.Add(statBadge);

        Grid.SetRow(previewGrid, 0);
        grid.Children.Add(previewGrid);

        var body = new StackPanel { Margin = new Thickness(16, 16, 16, 12) };
        var titleTb = new TextBlock
        {
            Text = prof.Name,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        body.Children.Add(titleTb);

        if (prof.HotkeyVk != 0)
        {
            var hkPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8)
            };
            hkPill.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
            var hkTxt = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            hkTxt.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
            WindowPlacementService.PopulateHotkeyTextBlock(hkTxt, prof.HotkeyMods, prof.HotkeyVk, prefix: "⌨ ");
            hkPill.Child = hkTxt;
            body.Children.Add(hkPill);
        }

        var subTb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(prof.Subtitle) ? L10n.T("card.defaultSub") : prof.Subtitle,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(subTb);

        foreach (var path in prof.Paths.Take(4))
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 7),
                BorderThickness = new Thickness(1)
            };
            chip.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

            var cg = new Grid();
            cg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var mName = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(path.MonitorName) ? "Display" : path.MonitorName,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            mName.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Grid.SetColumn(mName, 0);
            cg.Children.Add(mName);

            var mSpec = new TextBlock
            {
                Text = $"{path.ActiveCx}×{path.ActiveCy} · {path.RefreshHz:0}Hz" + (path.HdrEnabled ? " HDR" : ""),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            mSpec.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(mSpec, 1);
            cg.Children.Add(mSpec);
            chip.Child = cg;
            body.Children.Add(chip);
        }

        Grid.SetRow(body, 1);
        grid.Children.Add(body);

        var footerWrap = new Border { Padding = new Thickness(16, 0, 16, 16) };
        var ctaBtn = new Button
        {
            Content = isActive ? L10n.T("card.inUse") : L10n.T("card.apply"),
            Style = (Style)FindResource(isActive ? "OutlineBtn" : "PrimaryBtn"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 10, 0, 10),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold
        };
        ctaBtn.Click += (s, ev) => { ev.Handled = true; ApplyProfile(prof); };
        footerWrap.Child = ctaBtn;
        Grid.SetRow(footerWrap, 2);
        grid.Children.Add(footerWrap);

        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) ApplyProfile(prof);
        };

        card.Child = grid;
        return card;
    }

    private UIElement BuildMinimalAddCard(double cardW, double cardH)
    {
        var outer = new Grid
        {
            Width = cardW,
            Height = cardH,
            Margin = new Thickness(0),
            Cursor = Cursors.Hand
        };

        var dashedRect = new Rectangle
        {
            RadiusX = 12,
            RadiusY = 12,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 6, 4 }
        };
        dashedRect.SetResourceReference(Shape.FillProperty, "SurfaceBrush");
        dashedRect.SetResourceReference(Shape.StrokeProperty, "BorderSubtleBrush");
        outer.Children.Add(dashedRect);

        var centerStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var plusCircle = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(34),
            Margin = new Thickness(0, 0, 0, 16),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        plusCircle.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
        var plusIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 12,3 V 21 M 3,12 H 21"),
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        plusIcon.SetResourceReference(Shape.StrokeProperty, "BrandBrush");
        plusCircle.Child = plusIcon;
        centerStack.Children.Add(plusCircle);

        var addTitle = new TextBlock
        {
            Text = L10n.T("minimal.addTitle"),
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        addTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        centerStack.Children.Add(addTitle);

        var addSub = new TextBlock
        {
            Text = L10n.T("minimal.addSub"),
            FontSize = 11.5,
            Margin = new Thickness(16, 6, 16, 0),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        addSub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        centerStack.Children.Add(addSub);

        outer.Children.Add(centerStack);

        outer.MouseEnter += (_, _) => dashedRect.SetResourceReference(Shape.StrokeProperty, "BrandBrush");
        outer.MouseLeave += (_, _) => dashedRect.SetResourceReference(Shape.StrokeProperty, "BorderSubtleBrush");
        outer.MouseLeftButtonDown += (_, _) => SaveCurrent_Click(this, new RoutedEventArgs());

        return outer;
    }
}
