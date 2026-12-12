using System;
using System.Collections.Generic;

namespace DisplayDeck.Models;

public class SavedPath
{
    public string SourceAdapterPath { get; set; } = "";
    public uint SourceId { get; set; }
    public uint SrcWidth { get; set; }
    public uint SrcHeight { get; set; }
    public uint SrcPixelFormat { get; set; }
    public int SrcPosX { get; set; }
    public int SrcPosY { get; set; }

    public string TargetAdapterPath { get; set; } = "";
    public uint TargetId { get; set; }
    public string MonitorName { get; set; } = "";
    public string MonitorDevicePath { get; set; } = "";
    public uint OutputTechnology { get; set; }
    public uint Rotation { get; set; }
    public uint Scaling { get; set; }
    public uint RefreshNum { get; set; }
    public uint RefreshDen { get; set; }
    public uint ScanLineOrdering { get; set; }

    public ulong PixelRate { get; set; }
    public uint HSyncNum { get; set; }
    public uint HSyncDen { get; set; }
    public uint VSyncNum { get; set; }
    public uint VSyncDen { get; set; }
    public uint ActiveCx { get; set; }
    public uint ActiveCy { get; set; }
    public uint TotalCx { get; set; }
    public uint TotalCy { get; set; }
    public uint VideoStandard { get; set; }
    public uint TargetScanLineOrdering { get; set; }
    public bool HdrEnabled { get; set; }
    public int? SavedBrightness { get; set; }
    public string? SavedColorProfile { get; set; }

    internal SavedPath Copy() => (SavedPath)MemberwiseClone();

    public double RefreshHz => RefreshDen > 0 ? Math.Round((double)RefreshNum / RefreshDen, 1) : 60.0;
    public bool IsPortrait => Rotation == 2 || Rotation == 4;
    public uint LogicalWidth => IsPortrait ? SrcHeight : SrcWidth;
    public uint LogicalHeight => IsPortrait ? SrcWidth : SrcHeight;
}

public class DisplayProfile
{
    internal DisplayProfile CopyForEdit()
    {
        var copy = (DisplayProfile)MemberwiseClone();
        copy.Paths = Paths.ConvertAll(path => path.Copy());
        return copy;
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Subtitle { get; set; } = "";
    /// <summary>
    /// "preset" = universal system topology (Extend / PrimaryOnly / Duplicate)
    /// "custom" = user-saved hardware snapshot profile ("My Profiles")
    /// </summary>
    public string Category { get; set; } = "custom";
    /// <summary>
    /// Optional built-in topology action for universal presets: "extend", "primary", "clone", or empty for saved path snapshots.
    /// </summary>
    public string SystemAction { get; set; } = "";
    public bool IsPinned { get; set; }
    public bool IncludeBrightnessAndColor { get; set; }
    public uint HotkeyMods { get; set; }
    public uint HotkeyVk { get; set; }
    public string AccentTag { get; set; } = "indigo"; // "indigo", "blue", "purple", "emerald"
    public string CreatedAt { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    public string UpdatedAt { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    public List<SavedPath> Paths { get; set; } = new();
}

public class LiveMonitorInfo
{
    public int DisplayIndex { get; set; }
    public string MonitorName { get; set; } = "";
    public string MonitorDevicePath { get; set; } = "";
    public string AdapterName { get; set; } = "";
    public string AdapterPath { get; set; } = "";
    public uint AdapterLowPart { get; set; }
    public int AdapterHighPart { get; set; }
    public uint TargetId { get; set; }
    public uint SourceId { get; set; }
    public bool IsActive { get; set; }
    public bool IsPrimary { get; set; }
    public bool IsCloned { get; set; }
    public bool IsPortrait { get; set; }
    public uint OutputTechnology { get; set; }
    public string PortType { get; set; } = "";
    public string ResolutionText { get; set; } = "";
    public string RefreshText { get; set; } = "";
    public string PositionText { get; set; } = "";
    public bool HdrSupported { get; set; }
    public bool HdrEnabled { get; set; }
    public int? SavedBrightness { get; set; }
    public string? SavedColorProfile { get; set; }
    public string ShortLabel { get; set; } = "";
}
