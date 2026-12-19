using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DisplayDeck.Services;

/// <summary>
/// Centralized subtle CubicEase / SineEase micro-animation primitives for DisplayDeck.
/// </summary>
public static class AnimationHelper
{
    public static readonly IEasingFunction EaseInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
    public static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    public static readonly IEasingFunction EaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };
    public static readonly IEasingFunction SineInOut = new SineEase { EasingMode = EasingMode.EaseInOut };

    public static void AnimateDialogOpen(FrameworkElement root, ScaleTransform scale, int durationMs = 195)
    {
        var dur = TimeSpan.FromMilliseconds(durationMs);
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, dur) { EasingFunction = EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, dur) { EasingFunction = EaseOut });
    }

    public static void AnimateDialogClose(FrameworkElement root, ScaleTransform scale, Action onCompleted, int durationMs = 145)
    {
        var dur = TimeSpan.FromMilliseconds(durationMs);
        var fade = new DoubleAnimation(root.Opacity, 0, dur) { EasingFunction = EaseIn };
        fade.Completed += (_, _) => onCompleted();
        root.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale.ScaleX, 0.94, dur) { EasingFunction = EaseIn });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, 0.94, dur) { EasingFunction = EaseIn });
    }

    public static void AnimateWindowEntrance(FrameworkElement root, ScaleTransform scale, TranslateTransform translate, int durationMs = 210)
    {
        var dur = TimeSpan.FromMilliseconds(durationMs);
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, 1.0, dur) { EasingFunction = EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, 1.0, dur) { EasingFunction = EaseOut });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, dur) { EasingFunction = EaseOut });
    }

    public static void AnimateViewEntrance(FrameworkElement view, double offsetY = 8, int durationMs = 230)
    {
        var translate = new TranslateTransform(0, offsetY);
        view.RenderTransform = translate;

        var dur = TimeSpan.FromMilliseconds(durationMs);
        view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = EaseInOut });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, 0, dur) { EasingFunction = EaseInOut });
    }

    public static void AnimateHeaderChrome(FrameworkElement el, bool show, bool animate, bool withGearSpin = false, double slideX = 4)
    {
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        if (!animate)
        {
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.RenderTransform = Transform.Identity;
            el.Opacity = show ? 1 : 0;
            el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            el.IsHitTestVisible = show;
            return;
        }

        if (show)
        {
            if (el.Visibility == Visibility.Visible && el.IsHitTestVisible) return;
            el.Visibility = Visibility.Visible;
            el.IsHitTestVisible = true;
            var dur = TimeSpan.FromMilliseconds(180);
            var scale = new ScaleTransform(withGearSpin ? 0.88 : 0.97, withGearSpin ? 0.88 : 0.97);
            var trans = new TranslateTransform(withGearSpin ? 0 : slideX, 0);
            var rot = new RotateTransform(withGearSpin ? -24 : 0);
            var grp = new TransformGroup();
            grp.Children.Add(scale);
            grp.Children.Add(rot);
            grp.Children.Add(trans);
            el.RenderTransform = grp;

            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = EaseOut });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale.ScaleX, 1.0, dur) { EasingFunction = EaseOut });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, 1.0, dur) { EasingFunction = EaseOut });
            if (withGearSpin)
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-24, 0, dur) { EasingFunction = EaseOut });
            else
                trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(slideX, 0, dur) { EasingFunction = EaseOut });
        }
        else if (el.Visibility == Visibility.Visible && el.IsHitTestVisible)
        {
            el.IsHitTestVisible = false;
            var dur = TimeSpan.FromMilliseconds(150);
            var scale = new ScaleTransform(1.0, 1.0);
            var trans = new TranslateTransform(0, 0);
            var rot = new RotateTransform(0);
            var grp = new TransformGroup();
            grp.Children.Add(scale);
            grp.Children.Add(rot);
            grp.Children.Add(trans);
            el.RenderTransform = grp;

            var fade = new DoubleAnimation(el.Opacity, 0, dur) { EasingFunction = EaseInOut };
            fade.Completed += (_, _) =>
            {
                if (!el.IsHitTestVisible) el.Visibility = Visibility.Collapsed;
            };
            el.BeginAnimation(UIElement.OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, withGearSpin ? 0.88 : 0.97, dur) { EasingFunction = EaseInOut });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, withGearSpin ? 0.88 : 0.97, dur) { EasingFunction = EaseInOut });
            if (withGearSpin)
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 24, dur) { EasingFunction = EaseInOut });
            else
                trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, slideX, dur) { EasingFunction = EaseInOut });
        }
    }

    public static void AnimateBrushColor(DependencyObject target, DependencyProperty prop, Color toColor, bool animate, int durationMs = 175)
    {
        var currentBrush = target.GetValue(prop) as SolidColorBrush;
        Color fromColor = currentBrush?.Color ?? Color.FromArgb(0, toColor.R, toColor.G, toColor.B);
        if (fromColor.A == 0 && toColor.A > 0)
            fromColor = Color.FromArgb(0, toColor.R, toColor.G, toColor.B);

        var animBrush = new SolidColorBrush(animate ? fromColor : toColor);
        target.SetValue(prop, animBrush);

        if (animate && fromColor != toColor)
        {
            animBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(fromColor, toColor, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = EaseInOut });
        }
    }

    public static void AnimateMinimalCardIn(FrameworkElement fe, int index)
    {
        var trans = new TranslateTransform(0, 10);
        fe.RenderTransform = trans;
        fe.Opacity = 0;
        var delay = TimeSpan.FromMilliseconds(Math.Min(index, 5) * 28);
        var dur = TimeSpan.FromMilliseconds(230);
        fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { BeginTime = delay, EasingFunction = EaseInOut });
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, dur) { BeginTime = delay, EasingFunction = EaseInOut });
    }

    /// <summary>
    /// Smoothly expands or collapses a clipped child container vertically while gliding and fading its inner content
    /// using DisplayDeck's standard CubicEase curves.
    /// </summary>
    public static void AnimateVerticalReveal(
        FrameworkElement host,
        FrameworkElement inner,
        TranslateTransform innerTranslate,
        bool show,
        bool animate,
        ref int generation,
        int expandMs = 220,
        int collapseMs = 190)
    {
        int myGen = ++generation;
        host.Tag = myGen;

        if (!animate)
        {
            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            inner.BeginAnimation(UIElement.OpacityProperty, null);
            innerTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            host.Height = show ? double.NaN : 0;
            host.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            inner.Opacity = show ? 1 : 0;
            innerTranslate.Y = 0;
            return;
        }

        if (show)
        {
            double startH = host.Visibility == Visibility.Visible ? Math.Max(0, host.ActualHeight) : 0;
            host.Visibility = Visibility.Visible;

            double measureW = host.ActualWidth;
            if (measureW <= 1 && host.Parent is FrameworkElement parent && parent.ActualWidth > 1)
                measureW = parent.ActualWidth;
            if (measureW <= 1) measureW = 600;

            inner.Measure(new Size(measureW, double.PositiveInfinity));
            double targetH = inner.DesiredSize.Height;
            if (targetH <= 0) targetH = 64;

            var dur = TimeSpan.FromMilliseconds(expandMs);
            var hAnim = new DoubleAnimation(startH, targetH, dur) { EasingFunction = EaseInOut };
            int capturedGen = myGen;
            hAnim.Completed += (_, _) =>
            {
                if (host.Tag is int curGen && curGen != capturedGen) return;
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = double.NaN; // restore Auto so window resize / language wrap never clips
            };
            host.Tag = capturedGen;
            host.BeginAnimation(FrameworkElement.HeightProperty, hAnim);

            double startOpacity = startH > 1 ? inner.Opacity : 0;
            double startY = startH > 1 ? innerTranslate.Y : -10;
            inner.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(startOpacity, 1, TimeSpan.FromMilliseconds(Math.Max(120, expandMs - 20))) { EasingFunction = EaseOut });
            innerTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, dur) { EasingFunction = EaseOut });
        }
        else
        {
            if (host.Visibility != Visibility.Visible)
            {
                host.Height = 0;
                return;
            }

            double startH = Math.Max(0, host.ActualHeight);
            if (startH <= 0.5)
            {
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = 0;
                host.Visibility = Visibility.Collapsed;
                inner.Opacity = 0;
                innerTranslate.Y = 0;
                return;
            }

            var dur = TimeSpan.FromMilliseconds(collapseMs);
            var hAnim = new DoubleAnimation(startH, 0, dur) { EasingFunction = EaseInOut };
            int capturedGen = myGen;
            hAnim.Completed += (_, _) =>
            {
                if (host.Tag is int curGen && curGen != capturedGen) return;
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = 0;
                host.Visibility = Visibility.Collapsed;
                innerTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                innerTranslate.Y = 0;
            };
            host.Tag = capturedGen;
            host.BeginAnimation(FrameworkElement.HeightProperty, hAnim);

            inner.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(inner.Opacity, 0, TimeSpan.FromMilliseconds(Math.Max(100, collapseMs - 45))) { EasingFunction = EaseIn });
            innerTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(innerTranslate.Y, -8, dur) { EasingFunction = EaseInOut });
        }
    }
}
