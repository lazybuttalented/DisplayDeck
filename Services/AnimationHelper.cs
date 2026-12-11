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
}
