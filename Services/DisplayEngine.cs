using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DisplayDeck.Models;

namespace DisplayDeck.Services;

public static class DisplayEngine
{
    public const uint QDC_ALL_PATHS = 0x00000001;
    public const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    public const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;
    public const uint DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE = 1;
    public const uint DISPLAYCONFIG_MODE_INFO_TYPE_TARGET = 2;
    public const uint DISPLAYCONFIG_PATH_MODE_IDX_INVALID = 0xFFFFFFFF;

    public const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    public const uint SDC_TOPOLOGY_CLONE = 0x00000002;
    public const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x00000020;
    public const uint SDC_VALIDATE = 0x00000040;
    public const uint SDC_APPLY = 0x00000080;
    public const uint SDC_SAVE_TO_DATABASE = 0x00000200;
    public const uint SDC_ALLOW_CHANGES = 0x00000400;
    public const uint SDC_ALLOW_PATH_ORDER_CHANGES = 0x00001000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
        public bool EqualsLuid(LUID other) => LowPart == other.LowPart && HighPart == other.HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_2DREGION
    {
        public uint cx;
        public uint cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
    {
        public ulong pixelRate;
        public DISPLAYCONFIG_RATIONAL hSyncFreq;
        public DISPLAYCONFIG_RATIONAL vSyncFreq;
        public DISPLAYCONFIG_2DREGION activeSize;
        public DISPLAYCONFIG_2DREGION totalSize;
        public uint videoStandard;
        public uint scanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_TARGET_MODE
    {
        public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_SOURCE_MODE
    {
        public uint width;
        public uint height;
        public uint pixelFormat;
        public int posX;
        public int posY;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct DISPLAYCONFIG_MODE_INFO
    {
        [FieldOffset(0)] public uint infoType;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public LUID adapterId;
        [FieldOffset(16)] public DISPLAYCONFIG_TARGET_MODE targetMode;
        [FieldOffset(16)] public DISPLAYCONFIG_SOURCE_MODE sourceMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAYCONFIG_ADAPTER_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string adapterDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, [In] DISPLAYCONFIG_PATH_INFO[]? pathArray, uint numModeInfoArrayElements, [In] DISPLAYCONFIG_MODE_INFO[]? modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE setPacket);

    private static string GetAdapterPath(LUID id)
    {
        var an = new DISPLAYCONFIG_ADAPTER_NAME();
        an.header.type = 4;
        an.header.size = (uint)Marshal.SizeOf(an);
        an.header.adapterId = id;
        DisplayConfigGetDeviceInfo(ref an);
        return an.adapterDevicePath ?? "";
    }

    private static DISPLAYCONFIG_TARGET_DEVICE_NAME GetTargetName(LUID id, uint targetId)
    {
        var tn = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
        tn.header.type = 2;
        tn.header.size = (uint)Marshal.SizeOf(tn);
        tn.header.adapterId = id;
        tn.header.id = targetId;
        DisplayConfigGetDeviceInfo(ref tn);
        return tn;
    }

    private static bool GetHdrState(LUID id, uint targetId, out bool supported)
    {
        var ac = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
        ac.header.type = 9;
        ac.header.size = (uint)Marshal.SizeOf(ac);
        ac.header.adapterId = id;
        ac.header.id = targetId;
        int err = DisplayConfigGetDeviceInfo(ref ac);
        if (err != 0)
        {
            supported = false;
            return false;
        }
        supported = (ac.value & 1) != 0;
        return (ac.value & 2) != 0;
    }

    public static bool SetHdrState(LUID id, uint targetId, bool enable)
    {
        bool current = GetHdrState(id, targetId, out bool supported);
        if (!supported) return false;
        if (current == enable) return true;
        var st = new DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE();
        st.header.type = 10;
        st.header.size = (uint)Marshal.SizeOf(st);
        st.header.adapterId = id;
        st.header.id = targetId;
        st.value = enable ? 1u : 0u;
        return DisplayConfigSetDeviceInfo(ref st) == 0;
    }

    private static void Query(uint flags, out DISPLAYCONFIG_PATH_INFO[] paths, out DISPLAYCONFIG_MODE_INFO[] modes)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            int err = GetDisplayConfigBufferSizes(flags, out uint pc, out uint mc);
            if (err != 0) throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed ({err})");
            paths = new DISPLAYCONFIG_PATH_INFO[pc];
            modes = new DISPLAYCONFIG_MODE_INFO[mc];
            err = QueryDisplayConfig(flags, ref pc, paths, ref mc, modes, IntPtr.Zero);
            if (err == 0)
            {
                Array.Resize(ref paths, (int)pc);
                Array.Resize(ref modes, (int)mc);
                return;
            }
            if (err != ERROR_INSUFFICIENT_BUFFER)
                throw new InvalidOperationException($"QueryDisplayConfig failed ({err})");
        }
        throw new InvalidOperationException($"QueryDisplayConfig failed (ERROR_INSUFFICIENT_BUFFER ({ERROR_INSUFFICIENT_BUFFER}) after retries)");
    }

    public static string ExtractUidToken(string devPath)
    {
        if (string.IsNullOrEmpty(devPath)) return "";
        int idx = devPath.IndexOf("UID", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";
        int end = devPath.IndexOf('#', idx);
        return end > idx ? devPath[idx..end] : devPath[idx..];
    }

    public static string ExtractModelToken(string devPath)
    {
        if (string.IsNullOrEmpty(devPath)) return "";
        var parts = devPath.Split('#');
        return parts.Length > 1 ? parts[1] : "";
    }

    public static string FriendlyGpuName(string adapterPath, uint targetId)
    {
        bool isVirtualizedCrossAdapter = targetId >= 0x01000000;
        if (isVirtualizedCrossAdapter)
            return L10n.IsEnglish ? "Hybrid iGPU / Cross-Adapter" : "混合核显 / 跨卡桥接";
        if (adapterPath.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
            return L10n.IsEnglish ? "NVIDIA GPU" : "NVIDIA 显卡";
        if (adapterPath.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase))
            return L10n.IsEnglish ? "Intel Graphics" : "Intel 核显";
        if (adapterPath.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase))
            return L10n.IsEnglish ? "AMD Radeon GPU" : "AMD 显卡";
        return L10n.IsEnglish ? "Display Adapter" : "图形适配器";
    }

    public static string FriendlyPortType(uint tech) => tech switch
    {
        5 => "HDMI",
        6 => "LVDS",
        10 => "DisplayPort",
        11 => "eDP",
        4 => "DVI",
        0 => "VGA",
        0x80000000 => "Internal",
        _ => "Digital"
    };

    public static List<SavedPath> CaptureCurrentLayout()
    {
        Query(QDC_ONLY_ACTIVE_PATHS, out var paths, out var modes);
        var list = new List<SavedPath>();
        foreach (var p in paths)
        {
            var sm = modes[p.sourceInfo.modeInfoIdx].sourceMode;
            var tm = modes[p.targetInfo.modeInfoIdx].targetMode.targetVideoSignalInfo;
            var tn = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            bool hdrOn = GetHdrState(p.targetInfo.adapterId, p.targetInfo.id, out _);
            list.Add(new SavedPath
            {
                SourceAdapterPath = GetAdapterPath(p.sourceInfo.adapterId),
                SourceId = p.sourceInfo.id,
                SrcWidth = sm.width,
                SrcHeight = sm.height,
                SrcPixelFormat = sm.pixelFormat,
                SrcPosX = sm.posX,
                SrcPosY = sm.posY,
                TargetAdapterPath = GetAdapterPath(p.targetInfo.adapterId),
                TargetId = p.targetInfo.id,
                MonitorName = tn.monitorFriendlyDeviceName ?? "",
                MonitorDevicePath = tn.monitorDevicePath ?? "",
                OutputTechnology = p.targetInfo.outputTechnology,
                Rotation = p.targetInfo.rotation,
                Scaling = p.targetInfo.scaling,
                RefreshNum = p.targetInfo.refreshRate.Numerator,
                RefreshDen = p.targetInfo.refreshRate.Denominator,
                ScanLineOrdering = p.targetInfo.scanLineOrdering,
                PixelRate = tm.pixelRate,
                HSyncNum = tm.hSyncFreq.Numerator,
                HSyncDen = tm.hSyncFreq.Denominator,
                VSyncNum = tm.vSyncFreq.Numerator,
                VSyncDen = tm.vSyncFreq.Denominator,
                ActiveCx = tm.activeSize.cx,
                ActiveCy = tm.activeSize.cy,
                TotalCx = tm.totalSize.cx,
                TotalCy = tm.totalSize.cy,
                VideoStandard = tm.videoStandard,
                TargetScanLineOrdering = tm.scanLineOrdering,
                HdrEnabled = hdrOn
            });
        }
        return list;
    }

    public static List<LiveMonitorInfo> GetAllAvailableMonitors()
    {
        var result = new List<LiveMonitorInfo>();
        var seenKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Query(QDC_ONLY_ACTIVE_PATHS, out var activePaths, out var activeModes);
        var srcCounts = activePaths
            .GroupBy(p => $"{p.sourceInfo.adapterId.LowPart}:{p.sourceInfo.id}")
            .ToDictionary(g => g.Key, g => g.Count());

        int index = 1;
        foreach (var p in activePaths)
        {
            var adpPath = GetAdapterPath(p.targetInfo.adapterId);
            var tn = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            var uidKey = ExtractUidToken(tn.monitorDevicePath ?? "");
            var dedup = !string.IsNullOrEmpty(uidKey) ? uidKey : $"{p.targetInfo.adapterId.LowPart}:{p.targetInfo.id}";
            if (!seenKey.Add(dedup)) continue;

            var sm = activeModes[p.sourceInfo.modeInfoIdx].sourceMode;
            var tm = activeModes[p.targetInfo.modeInfoIdx].targetMode.targetVideoSignalInfo;
            bool hdrOn = GetHdrState(p.targetInfo.adapterId, p.targetInfo.id, out bool hdrSup);
            double hz = p.targetInfo.refreshRate.Denominator > 0
                ? Math.Round((double)p.targetInfo.refreshRate.Numerator / p.targetInfo.refreshRate.Denominator, 1)
                : 60;
            bool isPortrait = p.targetInfo.rotation == 2 || p.targetInfo.rotation == 4;
            string srcKey = $"{p.sourceInfo.adapterId.LowPart}:{p.sourceInfo.id}";
            string name = string.IsNullOrWhiteSpace(tn.monitorFriendlyDeviceName)
                ? (L10n.IsEnglish ? $"Display {index}" : $"显示器 {index}")
                : tn.monitorFriendlyDeviceName;

            result.Add(new LiveMonitorInfo
            {
                DisplayIndex = index,
                MonitorName = name,
                MonitorDevicePath = tn.monitorDevicePath ?? "",
                AdapterName = FriendlyGpuName(adpPath, p.targetInfo.id),
                AdapterPath = adpPath,
                AdapterLowPart = p.targetInfo.adapterId.LowPart,
                AdapterHighPart = p.targetInfo.adapterId.HighPart,
                TargetId = p.targetInfo.id,
                SourceId = p.sourceInfo.id,
                IsActive = true,
                IsPrimary = sm.posX == 0 && sm.posY == 0,
                IsCloned = srcCounts.TryGetValue(srcKey, out int c) && c > 1,
                IsPortrait = isPortrait,
                OutputTechnology = p.targetInfo.outputTechnology,
                PortType = FriendlyPortType(p.targetInfo.outputTechnology),
                ResolutionText = $"{tm.activeSize.cx}×{tm.activeSize.cy}" + (isPortrait ? L10n.T("mon.portrait") : ""),
                RefreshText = $"{hz:0.#} Hz",
                PositionText = $"({sm.posX}, {sm.posY})",
                HdrSupported = hdrSup,
                HdrEnabled = hdrOn,
                ShortLabel = $"#{index} · {name}"
            });
            index++;
        }

        Query(QDC_ALL_PATHS, out var allPaths, out _);
        foreach (var p in allPaths)
        {
            if (!p.targetInfo.targetAvailable) continue;
            var tn = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            var uidKey = ExtractUidToken(tn.monitorDevicePath ?? "");
            var dedup = !string.IsNullOrEmpty(uidKey) ? uidKey : $"{p.targetInfo.adapterId.LowPart}:{p.targetInfo.id}";
            if (!seenKey.Add(dedup)) continue;

            var adpPath = GetAdapterPath(p.targetInfo.adapterId);
            string name = string.IsNullOrWhiteSpace(tn.monitorFriendlyDeviceName)
                ? (L10n.IsEnglish ? $"Display {index}" : $"显示器 {index}")
                : tn.monitorFriendlyDeviceName;

            result.Add(new LiveMonitorInfo
            {
                DisplayIndex = index,
                MonitorName = name,
                MonitorDevicePath = tn.monitorDevicePath ?? "",
                AdapterName = FriendlyGpuName(adpPath, p.targetInfo.id),
                AdapterPath = adpPath,
                AdapterLowPart = p.targetInfo.adapterId.LowPart,
                AdapterHighPart = p.targetInfo.adapterId.HighPart,
                TargetId = p.targetInfo.id,
                IsActive = false,
                OutputTechnology = p.targetInfo.outputTechnology,
                PortType = FriendlyPortType(p.targetInfo.outputTechnology),
                ResolutionText = L10n.T("mon.disconnected"),
                RefreshText = "—",
                PositionText = L10n.T("mon.notEnabled"),
                HdrSupported = false,
                HdrEnabled = false,
                ShortLabel = $"#{index} · {name}"
            });
            index++;
        }

        return result;
    }

    public static string ApplySystemPreset(string systemAction, Action? committed = null, Func<bool>? stopped = null)
    {
        switch (systemAction.ToLowerInvariant())
        {
            case "extend":
            {
                int err = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
                if (err != 0) throw new InvalidOperationException($"SetDisplayConfig(EXTEND) failed ({err})");
                committed?.Invoke();
                return "Applied system Extend topology";
            }
            case "clone":
            {
                int err = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_CLONE | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
                if (err != 0) throw new InvalidOperationException($"SetDisplayConfig(CLONE) failed ({err})");
                committed?.Invoke();
                return "Applied system Clone topology";
            }
            case "primary":
            {
                // Keep only the current primary display (0,0) active
                var current = CaptureCurrentLayout();
                var primary = current.FirstOrDefault(p => p.SrcPosX == 0 && p.SrcPosY == 0) ?? current.FirstOrDefault();
                if (primary == null)
                {
                    int err = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_INTERNAL | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
                    if (err != 0) throw new InvalidOperationException($"SetDisplayConfig(INTERNAL) failed ({err})");
                    committed?.Invoke();
                    return "Applied Primary-only topology";
                }
                return ApplyLayout([primary], committed: committed, stopped: stopped);
            }
            default:
                throw new InvalidOperationException($"Unknown system action: {systemAction}");
        }
    }

    public static string ApplyProfile(DisplayProfile profile, Action? committed = null, Func<bool>? stopped = null)
    {
        if (!string.IsNullOrEmpty(profile.SystemAction))
            return ApplySystemPreset(profile.SystemAction, committed, stopped);
        return ApplyLayout(profile.Paths, committed: committed, stopped: stopped);
    }

    internal class LiveTarget
    {
        public LUID AdapterId;
        public string AdapterPath = "";
        public uint TargetId;
        public string MonitorName = "";
        public string MonitorDevicePath = "";
        public bool IsActive;
        public DISPLAYCONFIG_TARGET_MODE ActiveTargetMode;
        public DISPLAYCONFIG_PATH_TARGET_INFO ActiveTargetInfo;
    }

    private static List<LiveTarget> CollectLiveTargets()
    {
        var list = new List<LiveTarget>();
        var seen = new HashSet<string>();

        Query(QDC_ONLY_ACTIVE_PATHS, out var activePaths, out var activeModes);
        foreach (var p in activePaths)
        {
            string key = $"{p.targetInfo.adapterId.HighPart}:{p.targetInfo.adapterId.LowPart}:{p.targetInfo.id}";
            if (!seen.Add(key)) continue;
            var tn = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            list.Add(new LiveTarget
            {
                AdapterId = p.targetInfo.adapterId,
                AdapterPath = GetAdapterPath(p.targetInfo.adapterId),
                TargetId = p.targetInfo.id,
                MonitorName = tn.monitorFriendlyDeviceName ?? "",
                MonitorDevicePath = tn.monitorDevicePath ?? "",
                IsActive = true,
                ActiveTargetMode = activeModes[p.targetInfo.modeInfoIdx].targetMode,
                ActiveTargetInfo = p.targetInfo
            });
        }

        Query(QDC_ALL_PATHS, out var allPaths, out _);
        foreach (var p in allPaths)
        {
            if (!p.targetInfo.targetAvailable) continue;
            string key = $"{p.targetInfo.adapterId.HighPart}:{p.targetInfo.adapterId.LowPart}:{p.targetInfo.id}";
            if (!seen.Add(key)) continue;
            var tn = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            list.Add(new LiveTarget
            {
                AdapterId = p.targetInfo.adapterId,
                AdapterPath = GetAdapterPath(p.targetInfo.adapterId),
                TargetId = p.targetInfo.id,
                MonitorName = tn.monitorFriendlyDeviceName ?? "",
                MonitorDevicePath = tn.monitorDevicePath ?? "",
                IsActive = false
            });
        }
        return list;
    }

    /// <summary>
    /// Matches saved paths to live targets exclusively across 4 priority passes so duplicate monitor models
    /// never collide onto the same physical (AdapterId, TargetId) target.
    /// </summary>
    internal static List<(SavedPath Sp, LiveTarget Live)> ResolveLiveTargets(List<SavedPath> savedPaths, List<LiveTarget> live)
    {
        var matched = new LiveTarget?[savedPaths.Count];
        var used = new bool[live.Count];

        void RunPass(Func<SavedPath, LiveTarget, bool> predicate)
        {
            for (int i = 0; i < savedPaths.Count; i++)
            {
                if (matched[i] != null) continue;
                var sp = savedPaths[i];
                for (int j = 0; j < live.Count; j++)
                {
                    if (used[j]) continue;
                    if (predicate(sp, live[j]))
                    {
                        matched[i] = live[j];
                        used[j] = true;
                        break;
                    }
                }
            }
        }

        // Pass 1: exact MonitorDevicePath
        RunPass((sp, lt) =>
            !string.IsNullOrEmpty(sp.MonitorDevicePath) &&
            string.Equals(lt.MonitorDevicePath, sp.MonitorDevicePath, StringComparison.OrdinalIgnoreCase));

        // Pass 2: exact EDID/PnP UID token
        RunPass((sp, lt) =>
        {
            string savedUid = ExtractUidToken(sp.MonitorDevicePath);
            return !string.IsNullOrEmpty(savedUid) &&
                   string.Equals(ExtractUidToken(lt.MonitorDevicePath), savedUid, StringComparison.OrdinalIgnoreCase);
        });

        // Pass 3: monitor model token fallback (e.g. swapped cable port)
        RunPass((sp, lt) =>
        {
            string savedModel = ExtractModelToken(sp.MonitorDevicePath);
            return !string.IsNullOrEmpty(savedModel) &&
                   string.Equals(ExtractModelToken(lt.MonitorDevicePath), savedModel, StringComparison.OrdinalIgnoreCase);
        });

        // Pass 4: adapter path + CCD target ID fallback
        RunPass((sp, lt) =>
            string.Equals(lt.AdapterPath, sp.TargetAdapterPath, StringComparison.OrdinalIgnoreCase) &&
            lt.TargetId == sp.TargetId);

        var resolved = new List<(SavedPath Sp, LiveTarget Live)>();
        for (int i = 0; i < savedPaths.Count; i++)
        {
            if (matched[i] != null)
                resolved.Add((savedPaths[i], matched[i]!));
        }
        return resolved;
    }

    internal static bool ShouldReuseActiveTargetMode(SavedPath sp, LiveTarget lt, LUID tgtAdp, uint tgtId)
    {
        if (!lt.IsActive || !lt.AdapterId.EqualsLuid(tgtAdp) || lt.TargetId != tgtId)
            return false;

        if (sp.RefreshNum > 0 && sp.RefreshDen > 0 &&
            (lt.ActiveTargetInfo.refreshRate.Numerator != sp.RefreshNum ||
             lt.ActiveTargetInfo.refreshRate.Denominator != sp.RefreshDen))
            return false;

        if (sp.Scaling != 0 && lt.ActiveTargetInfo.scaling != sp.Scaling)
            return false;

        if (sp.ActiveCx > 0 && sp.ActiveCy > 0 &&
            (lt.ActiveTargetMode.targetVideoSignalInfo.activeSize.cx != sp.ActiveCx ||
             lt.ActiveTargetMode.targetVideoSignalInfo.activeSize.cy != sp.ActiveCy))
            return false;

        return true;
    }

    public static string ApplyLayout(List<SavedPath> savedPaths, bool validateOnly = false, Action? committed = null, bool requireAll = false, Func<bool>? stopped = null)
    {
        if (savedPaths == null || savedPaths.Count == 0)
            throw new InvalidOperationException(L10n.IsEnglish ? "No display paths in this profile." : "配置中没有任何显示器路径。");

        var live = CollectLiveTargets();
        var adapterMap = new Dictionary<string, LUID>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in live)
        {
            if (!string.IsNullOrEmpty(t.AdapterPath) && !adapterMap.ContainsKey(t.AdapterPath))
                adapterMap[t.AdapterPath] = t.AdapterId;
        }

        var resolved = ResolveLiveTargets(savedPaths, live);

        if (requireAll && (resolved.Count != savedPaths.Count || resolved.Any(pair =>
                !string.IsNullOrEmpty(pair.Sp.MonitorDevicePath) &&
                !string.Equals(pair.Sp.MonitorDevicePath, pair.Live.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException(L10n.IsEnglish ? "Display topology changed." : "屏幕连接已变化。");
        if (resolved.Count == 0)
            throw new InvalidOperationException(L10n.IsEnglish
                ? "None of the monitors saved in this profile are currently connected."
                : "当前未检测到此配置对应的任何已连接显示器。");

        bool hasOrigin = resolved.Any(r => r.Sp.SrcPosX == 0 && r.Sp.SrcPosY == 0);
        int offsetX = hasOrigin ? 0 : resolved[0].Sp.SrcPosX;
        int offsetY = hasOrigin ? 0 : resolved[0].Sp.SrcPosY;

        uint flags = validateOnly
            ? (SDC_VALIDATE | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES)
            : (SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);

        var (paths1, modes1, hdrList1) = BuildConfigArrays(resolved, adapterMap, offsetX, offsetY, useSavedVirtualTargetIfCrossAdapter: true, omitTargetModes: false);
        int err = SetDisplayConfig((uint)paths1.Length, paths1, (uint)modes1.Length, modes1, flags);

        if (err != 0)
        {
            var (paths2, modes2, hdrList2) = BuildConfigArrays(resolved, adapterMap, offsetX, offsetY, useSavedVirtualTargetIfCrossAdapter: false, omitTargetModes: true);
            err = SetDisplayConfig((uint)paths2.Length, paths2, (uint)modes2.Length, modes2, flags | SDC_ALLOW_PATH_ORDER_CHANGES);
            if (err == 0) hdrList1 = hdrList2;
        }

        if (err != 0)
        {
            var (paths3, modes3, hdrList3) = BuildConfigArrays(resolved, adapterMap, offsetX, offsetY, useSavedVirtualTargetIfCrossAdapter: true, omitTargetModes: true);
            err = SetDisplayConfig((uint)paths3.Length, paths3, (uint)modes3.Length, modes3, flags | SDC_ALLOW_PATH_ORDER_CHANGES);
            if (err == 0) hdrList1 = hdrList3;
        }

        if (err != 0)
            throw new InvalidOperationException($"SetDisplayConfig failed (error {err})");

        if (validateOnly) return "Validated";
        committed?.Invoke();
        Thread.Sleep(450);
        Query(QDC_ONLY_ACTIVE_PATHS, out var postPaths, out _);
        var active = postPaths.Select(p => new LiveTarget
        {
            AdapterId = p.targetInfo.adapterId,
            TargetId = p.targetInfo.id,
            MonitorDevicePath = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id).monitorDevicePath ?? ""
        }).ToList();
        var warnings = new List<string>();
        if (resolved.Count < savedPaths.Count)
            warnings.Add(L10n.IsEnglish ? "Some displays are disconnected" : "部分屏幕未连接");
        var matches = hdrList1.Select(h => (h, Target: MatchHdr(h.Identity, active))).ToList();
        foreach (var (desired, target) in matches)
        {
            if (stopped?.Invoke() == true) break;
            if (target == null || matches.Count(m => m.Target == target) != 1)
            {
                warnings.Add($"{desired.Name}: HDR " + (L10n.IsEnglish ? "identity uncertain" : "设备不明确"));
                continue;
            }
            var current = GetHdrState(target.AdapterId, target.TargetId, out bool supported);
            if (stopped?.Invoke() == true) break;
            if (!supported && !desired.Enabled) continue;
            if (!supported || (current != desired.Enabled && !SetHdrState(target.AdapterId, target.TargetId, desired.Enabled)))
                warnings.Add($"{desired.Name}: HDR " + (!supported
                    ? (L10n.IsEnglish ? "unavailable" : "不可用")
                    : (L10n.IsEnglish ? "failed" : "设置失败")));
        }
        if (warnings.Count > 0) throw new PartialDisplayException(string.Join("; ", warnings));
        return $"Applied ({resolved.Count} display path(s))";
    }

    internal sealed class PartialDisplayException(string message) : Exception(message);
    private sealed record HdrRequest(LiveTarget Identity, bool Enabled, string Name);

    internal static LiveTarget? MatchHdr(LiveTarget desired, List<LiveTarget> active)
    {
        static LiveTarget? Unique(List<LiveTarget> hits) => hits.Count == 1 ? hits[0] : null;
        if (desired.MonitorDevicePath.Length > 0)
        {
            var exact = active.Where(t => string.Equals(t.MonitorDevicePath, desired.MonitorDevicePath,
                StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) return Unique(exact);
            var uid = ExtractUidToken(desired.MonitorDevicePath);
            if (uid.Length > 0)
            {
                var byUid = active.Where(t => string.Equals(ExtractUidToken(t.MonitorDevicePath), uid,
                    StringComparison.OrdinalIgnoreCase) && string.Equals(ExtractModelToken(t.MonitorDevicePath),
                    ExtractModelToken(desired.MonitorDevicePath), StringComparison.OrdinalIgnoreCase)).ToList();
                if (byUid.Count > 0) return Unique(byUid);
            }
        }
        return Unique(active.Where(t => t.AdapterId.EqualsLuid(desired.AdapterId) && t.TargetId == desired.TargetId &&
            (t.MonitorDevicePath.Length == 0 || desired.MonitorDevicePath.Length == 0)).ToList());
    }

    private static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes, List<HdrRequest> HdrTargets) BuildConfigArrays(
        List<(SavedPath Sp, LiveTarget Live)> resolved,
        Dictionary<string, LUID> adapterMap,
        int offsetX,
        int offsetY,
        bool useSavedVirtualTargetIfCrossAdapter,
        bool omitTargetModes)
    {
        var newPaths = new List<DISPLAYCONFIG_PATH_INFO>();
        var newModes = new List<DISPLAYCONFIG_MODE_INFO>();
        var srcModeMap = new Dictionary<string, uint>();
        var hdrTargets = new List<HdrRequest>();

        foreach (var (sp, lt) in resolved)
        {
            if (!adapterMap.TryGetValue(sp.SourceAdapterPath, out var srcAdp))
                srcAdp = lt.AdapterId;

            LUID tgtAdp = lt.AdapterId;
            uint tgtId = lt.TargetId;

            bool isCrossAdapterClone = !tgtAdp.EqualsLuid(srcAdp);
            if (isCrossAdapterClone && useSavedVirtualTargetIfCrossAdapter && sp.TargetId >= 0x01000000)
            {
                tgtAdp = srcAdp;
                tgtId = sp.TargetId;
            }

            string srcKey = $"{srcAdp.HighPart}:{srcAdp.LowPart}:{sp.SourceId}";
            if (!srcModeMap.TryGetValue(srcKey, out uint srcModeIdx))
            {
                srcModeIdx = (uint)newModes.Count;
                var sm = new DISPLAYCONFIG_MODE_INFO
                {
                    infoType = DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
                    id = sp.SourceId,
                    adapterId = srcAdp,
                    sourceMode = new DISPLAYCONFIG_SOURCE_MODE
                    {
                        width = sp.SrcWidth,
                        height = sp.SrcHeight,
                        pixelFormat = sp.SrcPixelFormat,
                        posX = sp.SrcPosX - offsetX,
                        posY = sp.SrcPosY - offsetY
                    }
                };
                newModes.Add(sm);
                srcModeMap[srcKey] = srcModeIdx;
            }

            var p = new DISPLAYCONFIG_PATH_INFO
            {
                flags = DISPLAYCONFIG_PATH_ACTIVE,
                sourceInfo = new DISPLAYCONFIG_PATH_SOURCE_INFO
                {
                    adapterId = srcAdp,
                    id = sp.SourceId,
                    modeInfoIdx = srcModeIdx,
                    statusFlags = 0
                }
            };

            if (!omitTargetModes)
            {
                uint tgtModeIdx = (uint)newModes.Count;
                var tm = new DISPLAYCONFIG_MODE_INFO
                {
                    infoType = DISPLAYCONFIG_MODE_INFO_TYPE_TARGET,
                    id = tgtId,
                    adapterId = tgtAdp
                };

                if (ShouldReuseActiveTargetMode(sp, lt, tgtAdp, tgtId))
                {
                    tm.targetMode = lt.ActiveTargetMode;
                    var ati = lt.ActiveTargetInfo;
                    p.targetInfo = new DISPLAYCONFIG_PATH_TARGET_INFO
                    {
                        adapterId = tgtAdp,
                        id = tgtId,
                        modeInfoIdx = tgtModeIdx,
                        outputTechnology = ati.outputTechnology,
                        rotation = sp.Rotation,
                        scaling = ati.scaling,
                        refreshRate = ati.refreshRate,
                        scanLineOrdering = ati.scanLineOrdering
                    };
                }
                else
                {
                    tm.targetMode = new DISPLAYCONFIG_TARGET_MODE
                    {
                        targetVideoSignalInfo = new DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                        {
                            pixelRate = sp.PixelRate,
                            hSyncFreq = new DISPLAYCONFIG_RATIONAL { Numerator = sp.HSyncNum, Denominator = sp.HSyncDen },
                            vSyncFreq = new DISPLAYCONFIG_RATIONAL { Numerator = sp.VSyncNum, Denominator = sp.VSyncDen },
                            activeSize = new DISPLAYCONFIG_2DREGION { cx = sp.ActiveCx, cy = sp.ActiveCy },
                            totalSize = new DISPLAYCONFIG_2DREGION { cx = sp.TotalCx, cy = sp.TotalCy },
                            videoStandard = sp.VideoStandard,
                            scanLineOrdering = sp.TargetScanLineOrdering
                        }
                    };
                    p.targetInfo = new DISPLAYCONFIG_PATH_TARGET_INFO
                    {
                        adapterId = tgtAdp,
                        id = tgtId,
                        modeInfoIdx = tgtModeIdx,
                        outputTechnology = sp.OutputTechnology,
                        rotation = sp.Rotation,
                        scaling = sp.Scaling,
                        refreshRate = new DISPLAYCONFIG_RATIONAL { Numerator = sp.RefreshNum, Denominator = sp.RefreshDen },
                        scanLineOrdering = sp.ScanLineOrdering
                    };
                }
                newModes.Add(tm);
            }
            else
            {
                p.targetInfo = new DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    adapterId = tgtAdp,
                    id = tgtId,
                    modeInfoIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID,
                    outputTechnology = sp.OutputTechnology,
                    rotation = sp.Rotation,
                    scaling = sp.Scaling,
                    refreshRate = new DISPLAYCONFIG_RATIONAL { Numerator = sp.RefreshNum, Denominator = sp.RefreshDen },
                    scanLineOrdering = sp.ScanLineOrdering
                };
            }

            newPaths.Add(p);
            hdrTargets.Add(new HdrRequest(new LiveTarget
            {
                AdapterId = tgtAdp, TargetId = tgtId, MonitorDevicePath = lt.MonitorDevicePath
            }, sp.HdrEnabled, sp.MonitorName));
        }

        return (newPaths.ToArray(), newModes.ToArray(), hdrTargets);
    }

    internal enum MatchKind { None, Similar, Ambiguous, Exact }

    internal static (MatchKind Kind, string? Id) MatchProfiles(List<DisplayProfile> profiles, List<SavedPath> current)
    {
        if (current.Count == 0 || current.Any(p => string.IsNullOrEmpty(p.MonitorDevicePath)))
            return (MatchKind.None, null);
        static SavedPath[] Ordered(List<SavedPath> paths) =>
            paths.OrderBy(p => p.MonitorDevicePath, StringComparer.OrdinalIgnoreCase).ToArray();
        static bool Cloned(SavedPath a, SavedPath b) => a.SourceId == b.SourceId &&
            string.Equals(a.SourceAdapterPath, b.SourceAdapterPath, StringComparison.OrdinalIgnoreCase);
        var live = Ordered(current);
        if (live.Select(p => p.MonitorDevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != live.Length)
            return (MatchKind.Ambiguous, null);
        string? id = null;
        bool similar = false;
        foreach (var profile in profiles.Where(p => string.IsNullOrEmpty(p.SystemAction) && p.Paths.Count == live.Length))
        {
            var saved = Ordered(profile.Paths);
            if (!saved.Zip(live).All(pair => string.Equals(pair.First.MonitorDevicePath,
                    pair.Second.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))) continue;
            similar = true;
            if (!saved.Zip(live).All(pair =>
            {
                var (a, b) = pair;
                return a.SrcPosX == b.SrcPosX && a.SrcPosY == b.SrcPosY && a.Rotation == b.Rotation &&
                    a.SrcWidth == b.SrcWidth && a.SrcHeight == b.SrcHeight && a.HdrEnabled == b.HdrEnabled &&
                    Math.Abs(a.RefreshHz - b.RefreshHz) <= 0.101;
            })) continue;
            if (Enumerable.Range(0, live.Length).Any(i => Enumerable.Range(0, i).Any(j =>
                Cloned(live[i], live[j]) != Cloned(saved[i], saved[j])))) continue;
            if (id != null) return (MatchKind.Ambiguous, null);
            id = profile.Id;
        }
        if (id != null) return (MatchKind.Exact, id);
        return (similar ? MatchKind.Similar : MatchKind.None, null);
    }

    public static string? DetectMatchingProfileId(List<DisplayProfile> profiles, List<SavedPath>? preCapturedCurrent = null)
        => MatchProfiles(profiles, preCapturedCurrent ?? CaptureCurrentLayout()).Id;
}
