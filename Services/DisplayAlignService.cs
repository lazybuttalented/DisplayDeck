using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using DisplayDeck.Models;

namespace DisplayDeck.Services;

public enum AlignAxis
{
    Vertical,   // Side-by-side monitors: adjust target Y (Top) using left/right vertical rulers (+ up, - down)
    Horizontal  // Stacked monitors: adjust target X (Left) using top/bottom horizontal rulers (+ right, - left)
}

public static class DisplayAlignService
{
    public const double MinTick = -50.0;
    public const double MaxTick = 50.0;

    /// <summary>
    /// Automatically detects whether two monitors are arranged side-by-side (needs vertical alignment)
    /// or stacked vertically (needs horizontal alignment).
    /// </summary>
    public static AlignAxis DetectPreferredAxis(Rect referenceBounds, Rect targetBounds)
    {
        double refCx = referenceBounds.Left + referenceBounds.Width * 0.5;
        double refCy = referenceBounds.Top + referenceBounds.Height * 0.5;
        double tgtCx = targetBounds.Left + targetBounds.Width * 0.5;
        double tgtCy = targetBounds.Top + targetBounds.Height * 0.5;

        double normDx = Math.Abs(tgtCx - refCx) / Math.Max(1.0, (referenceBounds.Width + targetBounds.Width) * 0.5);
        double normDy = Math.Abs(tgtCy - refCy) / Math.Max(1.0, (referenceBounds.Height + targetBounds.Height) * 0.5);
        return normDx >= normDy ? AlignAxis.Vertical : AlignAxis.Horizontal;
    }

    /// <summary>
    /// Computes the new (Left, Top) virtual desktop position for the target monitor so that
    /// the given tick value on the target monitor's edge ruler lines up mathematically with
    /// the reference monitor's 0 mark (edge center).
    ///
    /// Ruler convention (center = 0, span = -50 to +50):
    ///   - Vertical edges (left/right): +50 at top edge, 0 at vertical center, -50 at bottom edge.
    ///   - Horizontal edges (top/bottom): -50 at left edge, 0 at horizontal center, +50 at right edge.
    /// </summary>
    public static (int NewLeft, int NewTop) ComputeAlignedPosition(
        Rect referenceBounds,
        Rect targetBounds,
        AlignAxis axis,
        double targetTickValue)
    {
        double clamped = Math.Clamp(targetTickValue, MinTick, MaxTick);

        if (axis == AlignAxis.Vertical)
        {
            double refCenterY = referenceBounds.Top + referenceBounds.Height * 0.5;
            double localYOnTarget = targetBounds.Height * (0.5 - clamped / 100.0);
            int newTop = (int)Math.Round(refCenterY - localYOnTarget);
            int newLeft = (int)Math.Round(targetBounds.Left);
            return (newLeft, newTop);
        }
        else
        {
            double refCenterX = referenceBounds.Left + referenceBounds.Width * 0.5;
            double localXOnTarget = targetBounds.Width * (0.5 + clamped / 100.0);
            int newLeft = (int)Math.Round(refCenterX - localXOnTarget);
            int newTop = (int)Math.Round(targetBounds.Top);
            return (newLeft, newTop);
        }
    }

    /// <summary>
    /// Inverse of ComputeAlignedPosition: computes which tick on the target monitor currently sits
    /// at the reference monitor's 0 mark in Windows' existing layout.
    /// </summary>
    public static double ComputeCurrentTickAtReferenceZero(Rect referenceBounds, Rect targetBounds, AlignAxis axis)
    {
        if (axis == AlignAxis.Vertical)
        {
            double refCenterY = referenceBounds.Top + referenceBounds.Height * 0.5;
            double frac = (refCenterY - targetBounds.Top) / Math.Max(1.0, targetBounds.Height);
            return Math.Round(Math.Clamp((0.5 - frac) * 100.0, MinTick, MaxTick), 1);
        }
        else
        {
            double refCenterX = referenceBounds.Left + referenceBounds.Width * 0.5;
            double frac = (refCenterX - targetBounds.Left) / Math.Max(1.0, targetBounds.Width);
            return Math.Round(Math.Clamp((frac - 0.5) * 100.0, MinTick, MaxTick), 1);
        }
    }

    /// <summary>
    /// Clones live CCD paths and moves all paths belonging to the target logical screen (including cloned outputs)
    /// to (newTargetLeft, newTargetTop), keeping the primary screen normalized at (0, 0).
    /// </summary>
    public static List<SavedPath> BuildMovedPaths(
        List<SavedPath> currentPaths,
        int oldTargetLeft,
        int oldTargetTop,
        int newTargetLeft,
        int newTargetTop)
    {
        var updated = currentPaths.Select(p => p.Copy()).ToList();

        bool targetWasPrimary = oldTargetLeft == 0 && oldTargetTop == 0;

        foreach (var p in updated)
        {
            if (p.SrcPosX == oldTargetLeft && p.SrcPosY == oldTargetTop)
            {
                p.SrcPosX = newTargetLeft;
                p.SrcPosY = newTargetTop;
            }
        }

        // Windows CCD expects the primary display source to remain at origin (0, 0)
        if (targetWasPrimary && (newTargetLeft != 0 || newTargetTop != 0))
        {
            int shiftX = newTargetLeft;
            int shiftY = newTargetTop;
            foreach (var p in updated)
            {
                p.SrcPosX -= shiftX;
                p.SrcPosY -= shiftY;
            }
        }

        return updated;
    }

    internal static void ApplyChecked(IReadOnlyList<WallpaperMonitorInfo> preview, List<SavedPath> original,
        WallpaperMonitorInfo? target, int left, int top)
    {
        using var lease = new DisplayLease();
        var fresh = WallpaperService.GetActiveMonitors();
        var paths = DisplayEngine.CaptureCurrentLayout();
        if (!WallpaperService.SameScreens(preview, fresh) ||
            (target != null && !paths.Any(p => p.SrcPosX == target.Left && p.SrcPosY == target.Top)) ||
            (target == null && !SameDevices(original, paths)))
            throw new InvalidOperationException(L10n.IsEnglish ? "Displays changed. Review the updated preview." : "显示器已变化，请检查刷新后的预览。");
        var updated = target == null ? original : BuildMovedPaths(paths, target.Left, target.Top, left, top);
        DisplayEngine.ApplyLayout(updated, requireAll: true);
    }

    internal static bool SameDevices(List<SavedPath> a, List<SavedPath> b) =>
        a.Count == b.Count && a.All(x => !string.IsNullOrEmpty(x.MonitorDevicePath) &&
            b.Count(y => string.Equals(x.MonitorDevicePath, y.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)) == 1);
}
