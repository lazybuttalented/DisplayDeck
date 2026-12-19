using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using DisplayDeck.Models;

namespace DisplayDeck.Services;

public enum AutoBrightnessState
{
    None,
    HardwareAlsOn,       // Detected passively via VESA MCCS VCP 0x66 (Ambient Light Sensor == 2)
    BrightnessOverridden // Detected universally via DDC/CI closed-loop readback mismatch
}

public class MonitorHardwareControlInfo
{
    public string UidKey { get; set; } = "";
    public string GdiName { get; set; } = "";
    public string DeviceKey { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public int PhysicalIndex { get; set; } = -1;

    public bool BrightnessSupported { get; set; }
    public bool IsWmiBrightness { get; set; }
    public int BrightnessMin { get; set; }
    public int BrightnessCurrent { get; set; }
    public int BrightnessMax { get; set; } = 100;

    public AutoBrightnessState AutoBrightness { get; set; } = AutoBrightnessState.None;
    public int LastRequestedBrightness { get; set; } = -1;

    public string CurrentColorProfile { get; set; } = "";
    public bool IsPerUserProfile { get; set; }
}

public static class MonitorControlService
{
    private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
    private const int WCS_SCOPE_SYSTEM = 0;
    private const int WCS_SCOPE_CURRENT_USER = 1;
    private const int CPT_ICC = 0;
    private const int CPST_NONE = 0;
    private const uint CLASS_MONITOR = 0x6D6E7472; // 'mntr'

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAMP
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] Red;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] Green;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] Blue;
    }

    private delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE dd, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint size, [Out] PHYSICAL_MONITOR[] arr);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr hPhys, out uint min, out uint cur, out uint max);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr hPhys, uint newBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hPhys, byte bVCPCode, out uint pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint size, [In] PHYSICAL_MONITOR[] arr);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsGetDefaultColorProfileSize(int scope, string deviceName, int cpt, int cpst, uint dwProfileID, out uint cbSize);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsGetDefaultColorProfile(int scope, string deviceName, int cpt, int cpst, uint dwProfileID, uint cbSize, StringBuilder profileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsSetDefaultColorProfile(int scope, string deviceName, int cpt, int cpst, uint dwProfileID, string? profileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsAssociateColorProfileWithDevice(int scope, string profileName, string deviceName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsSetUsePerUserProfiles(string deviceName, uint deviceClass, [MarshalAs(UnmanagedType.Bool)] bool usePerUserProfiles);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallColorProfileW(string? machineName, string profileName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDC(string lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool SetDeviceGammaRamp(IntPtr hdc, ref RAMP lpRamp);

    public static string WindowsColorFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "spool", "drivers", "color");

    public static List<string> ListInstalledColorProfiles()
    {
        try
        {
            if (!Directory.Exists(WindowsColorFolder)) return new List<string>();
            return Directory.EnumerateFiles(WindowsColorFolder)
                .Where(f => f.EndsWith(".icm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".icc", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Cast<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static bool IsInternalTechnology(uint outputTechnology) =>
        outputTechnology == 0x80000000u || outputTechnology == 6u || outputTechnology == 11u;

    private static bool GetMonitorBrightnessWithRetry(IntPtr hPhys, out uint min, out uint cur, out uint max)
    {
        if (GetMonitorBrightness(hPhys, out min, out cur, out max) && max > min) return true;
        Thread.Sleep(40);
        return GetMonitorBrightness(hPhys, out min, out cur, out max) && max > min;
    }

    private static bool SetMonitorBrightnessWithRetry(IntPtr hPhys, uint val)
    {
        if (SetMonitorBrightness(hPhys, val)) return true;
        Thread.Sleep(40);
        return SetMonitorBrightness(hPhys, val);
    }

    private static void SafeReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.FinalReleaseComObject(obj); } catch { }
        }
    }

    /// <summary>
    /// Reads built-in laptop panel brightness via Windows WMI (root\wmi -> WmiMonitorBrightness) using native COM (zero NuGet deps).
    /// </summary>
    public static bool TryReadWmiBrightness(out int current)
    {
        current = 0;
        object? locatorObj = null, servicesObj = null, resultsObj = null;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType == null) return false;
            locatorObj = Activator.CreateInstance(locatorType);
            if (locatorObj == null) return false;
            dynamic locator = locatorObj;
            servicesObj = locator.ConnectServer(".", @"root\wmi");
            dynamic services = servicesObj;
            resultsObj = services.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (dynamic item in (System.Collections.IEnumerable)resultsObj)
            {
                try
                {
                    current = Convert.ToInt32(item.CurrentBrightness);
                    return true;
                }
                finally { SafeReleaseCom(item); }
            }
        }
        catch { }
        finally
        {
            SafeReleaseCom(resultsObj);
            SafeReleaseCom(servicesObj);
            SafeReleaseCom(locatorObj);
        }
        return false;
    }

    /// <summary>
    /// Sets built-in laptop panel brightness via Windows WMI (root\wmi -> WmiMonitorBrightnessMethods.WmiSetBrightness).
    /// </summary>
    public static bool TrySetWmiBrightness(int brightness)
    {
        object? locatorObj = null, servicesObj = null, resultsObj = null;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType == null) return false;
            locatorObj = Activator.CreateInstance(locatorType);
            if (locatorObj == null) return false;
            dynamic locator = locatorObj;
            servicesObj = locator.ConnectServer(".", @"root\wmi");
            dynamic services = servicesObj;
            resultsObj = services.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods");
            byte clamped = (byte)Math.Clamp(brightness, 0, 100);
            foreach (dynamic item in (System.Collections.IEnumerable)resultsObj)
            {
                try
                {
                    item.WmiSetBrightness(1, clamped);
                    return true;
                }
                finally { SafeReleaseCom(item); }
            }
        }
        catch { }
        finally
        {
            SafeReleaseCom(resultsObj);
            SafeReleaseCom(servicesObj);
            SafeReleaseCom(locatorObj);
        }
        return false;
    }

    public static Dictionary<string, MonitorHardwareControlInfo> ProbeAllActiveControls(Dictionary<string, uint>? techByUid = null)
    {
        var map = new Dictionary<string, MonitorHardwareControlInfo>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // If caller didn't pass output technology map, resolve quickly from CCD active layout
        if (techByUid == null)
        {
            techByUid = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in DisplayEngine.CaptureCurrentLayout())
                {
                    string u = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
                    if (!string.IsNullOrEmpty(u)) techByUid[u] = p.OutputTechnology;
                }
            }
            catch { }
        }

        int? cachedWmiBrightness = null;
        bool wmiProbed = false;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMon, ref mi)) return true;

            // Enumerate all monitors attached to this GDI display (handles cloned displays cleanly)
            var devEntries = new List<(string DeviceKey, string DeviceId, string Uid)>();
            for (uint idx = 0; idx < 8; idx++)
            {
                var ddIf = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(mi.szDevice, idx, ref ddIf, EDD_GET_DEVICE_INTERFACE_NAME)) break;
                var ddKey = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                EnumDisplayDevices(mi.szDevice, idx, ref ddKey, 0);
                string uid = DisplayEngine.ExtractUidToken(ddIf.DeviceID ?? "");
                if (string.IsNullOrEmpty(uid)) uid = $"{mi.szDevice}:{idx}";
                devEntries.Add((ddKey.DeviceKey ?? "", ddIf.DeviceID ?? "", uid));
            }

            // Probe physical DDC/CI brightness handles aligned with devEntries
            uint physCount = 0;
            PHYSICAL_MONITOR[]? physArr = null;
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out physCount) && physCount > 0)
            {
                physArr = new PHYSICAL_MONITOR[physCount];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, physCount, physArr))
                    physArr = null;
            }

            try
            {
                for (int i = 0; i < devEntries.Count; i++)
                {
                    var (devKey, devId, uid) = devEntries[i];
                    var info = new MonitorHardwareControlInfo
                    {
                        UidKey = uid,
                        GdiName = mi.szDevice,
                        DeviceKey = devKey,
                        DeviceId = devId,
                        PhysicalIndex = i
                    };

                    if (physArr != null && i < physArr.Length)
                    {
                        if (GetMonitorBrightnessWithRetry(physArr[i].hPhysicalMonitor, out uint mn, out uint cr, out uint mx))
                        {
                            info.BrightnessSupported = true;
                            info.BrightnessMin = (int)mn;
                            info.BrightnessCurrent = (int)cr;
                            info.BrightnessMax = (int)mx;

                            // Passive VESA MCCS 2.2A standard Ambient Light Sensor check (VCP 0x66: 1=Off, 2=On)
                            if (GetVCPFeatureAndVCPFeatureReply(physArr[i].hPhysicalMonitor, 0x66, out _, out uint alsCur, out uint alsMax) &&
                                alsMax <= 4 && alsCur == 2)
                            {
                                info.AutoBrightness = AutoBrightnessState.HardwareAlsOn;
                            }
                        }
                    }

                    // Fallback to WMI for internal laptop displays (eDP / LVDS / Internal) when DDC/CI is unavailable
                    if (!info.BrightnessSupported && techByUid.TryGetValue(uid, out uint tech) && IsInternalTechnology(tech))
                    {
                        if (!wmiProbed)
                        {
                            wmiProbed = true;
                            if (TryReadWmiBrightness(out int wmiCur))
                                cachedWmiBrightness = wmiCur;
                        }
                        if (cachedWmiBrightness.HasValue)
                        {
                            info.BrightnessSupported = true;
                            info.IsWmiBrightness = true;
                            info.BrightnessMin = 0;
                            info.BrightnessMax = 100;
                            info.BrightnessCurrent = cachedWmiBrightness.Value;
                        }
                    }

                    // Query active default ICC/ICM profile (User scope first, fallback System scope)
                    if (!string.IsNullOrEmpty(devKey))
                    {
                        string userProf = GetDefaultProfile(WCS_SCOPE_CURRENT_USER, devKey);
                        if (!string.IsNullOrEmpty(userProf))
                        {
                            info.CurrentColorProfile = userProf;
                            info.IsPerUserProfile = true;
                        }
                        else
                        {
                            info.CurrentColorProfile = GetDefaultProfile(WCS_SCOPE_SYSTEM, devKey);
                            info.IsPerUserProfile = false;
                        }
                    }

                    if (!map.TryAdd(uid, info)) ambiguous.Add(uid);
                }
            }
            finally
            {
                if (physArr != null && physCount > 0)
                    DestroyPhysicalMonitors(physCount, physArr);
            }

            return true;
        }, IntPtr.Zero);

        foreach (string uid in ambiguous) map.Remove(uid);
        return map;
    }

    private static string GetDefaultProfile(int scope, string deviceKey)
    {
        try
        {
            if (WcsGetDefaultColorProfileSize(scope, deviceKey, CPT_ICC, CPST_NONE, 0, out uint sz) && sz > 0)
            {
                var sb = new StringBuilder((int)(sz / 2) + 4);
                if (WcsGetDefaultColorProfile(scope, deviceKey, CPT_ICC, CPST_NONE, 0, sz, sb))
                    return sb.ToString().Trim();
            }
        }
        catch { }
        return "";
    }

    public static int? ReadBrightness(string gdiName, int physicalIndex)
    {
        int? result = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMon, ref mi)) return true;
            if (!mi.szDevice.Equals(gdiName, StringComparison.OrdinalIgnoreCase)) return true;

            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint cnt) && cnt > 0)
            {
                var arr = new PHYSICAL_MONITOR[cnt];
                if (GetPhysicalMonitorsFromHMONITOR(hMon, cnt, arr))
                {
                    try
                    {
                        if (physicalIndex >= 0 && physicalIndex < arr.Length &&
                            GetMonitorBrightnessWithRetry(arr[physicalIndex].hPhysicalMonitor, out _, out uint cr, out _))
                        {
                            result = (int)cr;
                        }
                    }
                    finally
                    {
                        DestroyPhysicalMonitors(cnt, arr);
                    }
                }
            }
            return false;
        }, IntPtr.Zero);
        return result;
    }

    internal static int MapBrightnessPercentToHardware(int percent, int hwMin, int hwMax)
    {
        int clampedPct = Math.Clamp(percent, 0, 100);
        if (hwMax <= hwMin) return Math.Max(0, hwMin);
        if (hwMin == 0 && hwMax == 100) return clampedPct;
        return Math.Clamp((int)Math.Round(hwMin + (hwMax - hwMin) * (clampedPct / 100.0)), hwMin, hwMax);
    }

    internal static int MapHardwareToBrightnessPercent(int hwVal, int hwMin, int hwMax)
    {
        if (hwMax <= hwMin) return Math.Clamp(hwVal, 0, 100);
        if (hwMin == 0 && hwMax == 100) return Math.Clamp(hwVal, 0, 100);
        return Math.Clamp((int)Math.Round((hwVal - hwMin) * 100.0 / (hwMax - hwMin)), 0, 100);
    }

    public static bool SetBrightness(string gdiName, int physicalIndex, int value, int hwMin = 0, int hwMax = 100)
    {
        bool success = false;
        int minBound = Math.Max(0, hwMin);
        int maxBound = Math.Max(minBound, hwMax);
        uint clamped = (uint)Math.Clamp(value, minBound, maxBound);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMon, ref mi)) return true;
            if (!mi.szDevice.Equals(gdiName, StringComparison.OrdinalIgnoreCase)) return true;

            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint cnt) && cnt > 0)
            {
                var arr = new PHYSICAL_MONITOR[cnt];
                if (GetPhysicalMonitorsFromHMONITOR(hMon, cnt, arr))
                {
                    try
                    {
                        if (physicalIndex >= 0 && physicalIndex < arr.Length)
                            success = SetMonitorBrightnessWithRetry(arr[physicalIndex].hPhysicalMonitor, clamped);
                    }
                    finally
                    {
                        DestroyPhysicalMonitors(cnt, arr);
                    }
                }
            }
            return false; // stop enumerating
        }, IntPtr.Zero);
        return success;
    }

    /// <summary>
    /// Populates SavedBrightness (normalized 0..100%) and SavedColorProfile on each path from live hardware controls.
    /// </summary>
    public static void CaptureBrightnessAndColorIntoPaths(List<SavedPath> paths)
    {
        if (paths == null || paths.Count == 0) return;
        var techMap = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            string u = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
            if (!string.IsNullOrEmpty(u)) techMap[u] = p.OutputTechnology;
        }
        var controls = ProbeAllActiveControls(techMap);
        foreach (var p in paths)
        {
            string u = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
            if (string.IsNullOrEmpty(u) || !controls.TryGetValue(u, out var ctrl)) continue;
            p.SavedBrightness = ctrl.BrightnessSupported
                ? MapHardwareToBrightnessPercent(ctrl.BrightnessCurrent, ctrl.BrightnessMin, ctrl.BrightnessMax)
                : null;
            p.SavedColorProfile = string.IsNullOrWhiteSpace(ctrl.CurrentColorProfile) ? "" : ctrl.CurrentColorProfile;
        }
    }

    /// <summary>
    /// Restores saved brightness (WMI or DDC/CI with actual hardware range and ambient-cap scaling awareness) and ICM/ICC color profiles for a profile's paths.
    /// </summary>
    internal sealed class MediaResult
    {
        internal int Applied;
        internal readonly List<string> Issues = new();
        internal void Record(string name, bool success)
        {
            if (success) Applied++;
            else Issues.Add(name);
        }
    }

    internal static MediaResult ApplySavedBrightnessAndColor(List<SavedPath> paths, Func<bool>? stopped = null)
    {
        var result = new MediaResult();
        var requested = paths.Where(p => p.SavedBrightness.HasValue || p.SavedColorProfile != null).ToList();
        if (requested.Count == 0) return result;
        var controls = ProbeAllActiveControls();
        foreach (var p in requested)
        {
            if (stopped?.Invoke() == true) break;
            string uid = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
            string label = p.MonitorName;
            if (string.IsNullOrEmpty(uid) || !controls.TryGetValue(uid, out var ctrl) ||
                paths.Count(x => string.Equals(DisplayEngine.ExtractUidToken(x.MonitorDevicePath), uid, StringComparison.OrdinalIgnoreCase)) != 1)
            {
                result.Issues.Add(label + (L10n.IsEnglish ? " unavailable or ambiguous" : " 不可用或身份不明确"));
                continue;
            }
            string brightness = label + (L10n.IsEnglish ? " brightness" : " 亮度");
            if (p.SavedBrightness.HasValue && !ctrl.BrightnessSupported) result.Issues.Add(brightness);
            if (p.SavedBrightness.HasValue && ctrl.BrightnessSupported)
            {
                int desiredPct = Math.Clamp(p.SavedBrightness.Value, 0, 100);
                if (ctrl.IsWmiBrightness)
                {
                    result.Record(brightness, TrySetWmiBrightness(desiredPct));
                }
                else
                {
                    int targetPct = desiredPct;
                    bool rawMode = L10n.Settings.BrightnessRawModeByUid.TryGetValue(uid, out bool rm) && rm;
                    if (!rawMode && L10n.Settings.PersistedBrightnessCaps.TryGetValue(uid, out int cap) && cap > 0 && cap < 100)
                    {
                        targetPct = Math.Clamp((int)Math.Round(Math.Min(desiredPct, cap) * 100.0 / cap), 0, 100);
                    }
                    int ddcTarget = MapBrightnessPercentToHardware(targetPct, ctrl.BrightnessMin, ctrl.BrightnessMax);
                    result.Record(brightness, SetBrightness(ctrl.GdiName, ctrl.PhysicalIndex, ddcTarget, ctrl.BrightnessMin, ctrl.BrightnessMax));
                }
            }

            if (stopped?.Invoke() == true) break;
            if (p.SavedColorProfile != null && string.IsNullOrEmpty(ctrl.DeviceKey)) result.Issues.Add(label + " ICC");
            if (p.SavedColorProfile != null && !string.IsNullOrEmpty(ctrl.DeviceKey))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(p.SavedColorProfile))
                        ResetColorProfile(ctrl.GdiName, ctrl.DeviceKey);
                    else
                        ApplyColorProfile(ctrl.GdiName, ctrl.DeviceKey, p.SavedColorProfile);
                    result.Applied++;
                }
                catch (Exception ex) { result.Issues.Add($"{label} ICC: {ex.Message}"); }
            }
        }
        return result;
    }

    internal static string? ResolveColorProfileForReload(
        string uid,
        IReadOnlyDictionary<string, string>? matchedProfileColorByUid,
        IReadOnlyDictionary<string, string>? preferredByUid,
        string? liveCurrentProfile)
    {
        if (!string.IsNullOrEmpty(uid))
        {
            if (matchedProfileColorByUid != null &&
                matchedProfileColorByUid.TryGetValue(uid, out var profColor) &&
                !string.IsNullOrWhiteSpace(profColor))
                return profColor;

            if (preferredByUid != null &&
                preferredByUid.TryGetValue(uid, out var prefColor) &&
                !string.IsNullOrWhiteSpace(prefColor))
                return prefColor;
        }

        return string.IsNullOrWhiteSpace(liveCurrentProfile) ? null : liveCurrentProfile;
    }

    /// <summary>
    /// Snapshots currently assigned Windows WCS color profiles into settings so enabling
    /// "Reload color profiles on startup" immediately protects existing monitor ICM/ICC setups.
    /// </summary>
    public static async System.Threading.Tasks.Task<int> SnapshotActiveColorProfilesToSettingsAsync()
    {
        int added = 0;
        try
        {
            var controls = await System.Threading.Tasks.Task.Run(() => ProbeAllActiveControls());
            foreach (var (uid, ctrl) in controls)
            {
                if (string.IsNullOrEmpty(uid) || string.IsNullOrWhiteSpace(ctrl.CurrentColorProfile))
                    continue;
                if (!L10n.Settings.PreferredColorProfilesByUid.ContainsKey(uid))
                {
                    L10n.Settings.PreferredColorProfilesByUid[uid] = ctrl.CurrentColorProfile;
                    added++;
                }
            }
            if (added > 0)
                L10n.Save();
        }
        catch (Exception ex)
        {
            ProfileStore.Log($"[Startup Color Snapshot] {ex.Message}");
        }
        return added;
    }

    /// <summary>
    /// Re-applies ICM/ICC color profiles and embedded VCGT calibration LUTs for all active monitors on startup.
    /// </summary>
    public static int ReloadColorProfilesOnStartup(List<SavedPath>? matchedProfilePaths = null)
    {
        var matchedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (matchedProfilePaths != null)
        {
            foreach (var p in matchedProfilePaths)
            {
                string u = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
                if (!string.IsNullOrEmpty(u) && !string.IsNullOrWhiteSpace(p.SavedColorProfile))
                    matchedMap[u] = p.SavedColorProfile;
            }
        }

        var preferredSnapshot = new Dictionary<string, string>(
            L10n.Settings.PreferredColorProfilesByUid,
            StringComparer.OrdinalIgnoreCase);

        var controls = ProbeAllActiveControls();
        int reloaded = 0;

        foreach (var (uid, ctrl) in controls)
        {
            if (string.IsNullOrEmpty(ctrl.DeviceKey)) continue;
            string? targetProfile = ResolveColorProfileForReload(uid, matchedMap, preferredSnapshot, ctrl.CurrentColorProfile);
            if (string.IsNullOrWhiteSpace(targetProfile)) continue;

            try
            {
                string applied = ApplyColorProfile(ctrl.GdiName, ctrl.DeviceKey, targetProfile);
                reloaded++;
                ProfileStore.Log($"[Startup Color Reload] Applied '{applied}' on {uid}");
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"[Startup Color Reload ERROR] {uid} ({targetProfile}): {ex.Message}");
            }
        }

        return reloaded;
    }

    internal static void CheckSameProfile(string source, string existing)
    {
        using var a = File.OpenRead(source);
        using var b = File.OpenRead(existing);
        if (a.Length != b.Length || !System.Security.Cryptography.SHA256.HashData(a)
            .SequenceEqual(System.Security.Cryptography.SHA256.HashData(b)))
            throw new IOException(L10n.IsEnglish
                ? "A different color profile has the same name. Rename the file and retry."
                : "同名颜色配置内容不同，请重命名后重试。");
    }

    internal static void InstallColorProfileFile(string sourcePath)
    {
        string fullSrc = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSrc))
            throw new FileNotFoundException("Color profile file not found.", fullSrc);

        string ext = Path.GetExtension(fullSrc);
        if (!ext.Equals(".icm", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".icc", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only .icm and .icc color profiles can be installed.");

        string fileName = Path.GetFileName(fullSrc);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException("Invalid color profile filename.");

        string systemDest = Path.Combine(WindowsColorFolder, fileName);
        if (string.Equals(fullSrc, Path.GetFullPath(systemDest), StringComparison.OrdinalIgnoreCase))
            return;

        if (File.Exists(systemDest)) { CheckSameProfile(fullSrc, systemDest); return; }
        if (!InstallColorProfileW(null, fullSrc) && !File.Exists(systemDest))
        {
            Directory.CreateDirectory(WindowsColorFolder);
            File.Copy(fullSrc, systemDest, overwrite: false);
        }
    }

    /// <summary>
    /// Installs (if external), associates, and sets a default .icm/.icc color profile for the target monitor.
    /// Also loads any embedded VCGT calibration LUT immediately if present.
    /// </summary>
    public static string ApplyColorProfile(string gdiName, string deviceKey, string profilePathOrName)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
            throw new InvalidOperationException("Missing monitor device key.");

        string fileName = Path.GetFileName(profilePathOrName);
        string systemDest = Path.Combine(WindowsColorFolder, fileName);

        // If user browsed an external .icm/.icc file not yet in Windows\System32\spool\drivers\color, install it
        if (Path.IsPathRooted(profilePathOrName) && File.Exists(profilePathOrName) &&
            !string.Equals(Path.GetFullPath(profilePathOrName), Path.GetFullPath(systemDest), StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(systemDest))
            {
                bool installed = InstallColorProfileW(null, profilePathOrName);
                if (!installed && !File.Exists(systemDest))
                {
                    // Copying into System32\spool\drivers\color requires UAC elevation if running non-elevated.
                    // Elevate DisplayDeck itself with a dedicated --install-icc verb (zero PowerShell / shell quoting risk).
                    string fullSrc = Path.GetFullPath(profilePathOrName);
                    string selfExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DisplayDeck.exe");
                    if (fullSrc.Contains('"') || !File.Exists(selfExe))
                        throw new InvalidOperationException(L10n.IsEnglish
                            ? "Could not install profile into Windows Color folder (invalid path or executable missing)."
                            : "未能将颜色配置文件安装到 Windows 颜色目录（路径无效或主程序缺失）。");

                    var psi = new ProcessStartInfo
                    {
                        FileName = selfExe,
                        Arguments = $"--install-icc \"{fullSrc}\"",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var proc = Process.Start(psi);
                    if (proc == null || !proc.WaitForExit(15000))
                        throw new TimeoutException(L10n.IsEnglish ? "Color profile installation timed out." : "安装颜色配置超时。");
                    if (proc.ExitCode != 0)
                        throw new IOException(L10n.IsEnglish ? "Color profile installation failed." : "安装颜色配置失败。");
                    if (!File.Exists(systemDest))
                        throw new InvalidOperationException(L10n.IsEnglish
                            ? "Could not install profile into Windows Color folder (administrator permission required)."
                            : "未能将颜色配置文件安装到 Windows 颜色目录（需要管理员权限）。");
                }
            }
            CheckSameProfile(profilePathOrName, systemDest);
        }

        if (!WcsSetUsePerUserProfiles(deviceKey, CLASS_MONITOR, true))
            throw new InvalidOperationException($"WcsSetUsePerUserProfiles failed ({Marshal.GetLastWin32Error()})");
        WcsAssociateColorProfileWithDevice(WCS_SCOPE_CURRENT_USER, fileName, deviceKey);
        bool ok = WcsSetDefaultColorProfile(WCS_SCOPE_CURRENT_USER, deviceKey, CPT_ICC, CPST_NONE, 0, fileName);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"WcsSetDefaultColorProfile failed (error {err})");
        }

        // Apply embedded VCGT calibration table (if present in the .icm/.icc file) immediately to display LUT
        string resolvedFile = File.Exists(systemDest) ? systemDest : profilePathOrName;
        if (File.Exists(resolvedFile))
            TryApplyVcgtFromIcc(gdiName, resolvedFile);

        return fileName;
    }

    public static void ResetColorProfile(string gdiName, string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return;
        WcsSetDefaultColorProfile(WCS_SCOPE_CURRENT_USER, deviceKey, CPT_ICC, CPST_NONE, 0, null);
        if (!WcsSetUsePerUserProfiles(deviceKey, CLASS_MONITOR, false))
            throw new InvalidOperationException($"WcsSetUsePerUserProfiles failed ({Marshal.GetLastWin32Error()})");
        ApplyLinearGammaRamp(gdiName);
    }

    private static void ApplyLinearGammaRamp(string gdiName)
    {
        if (string.IsNullOrWhiteSpace(gdiName)) return;
        IntPtr hdc = CreateDC("DISPLAY", gdiName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return;
        try
        {
            var ramp = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            for (int i = 0; i < 256; i++)
            {
                ushort v = (ushort)(i * 257);
                ramp.Red[i] = v;
                ramp.Green[i] = v;
                ramp.Blue[i] = v;
            }
            SetDeviceGammaRamp(hdc, ref ramp);
        }
        finally
        {
            DeleteDC(hdc);
        }
    }

    internal enum VcgtParseStatus
    {
        Parsed,
        NoTag,
        Malformed
    }

    /// <summary>
    /// Parses the standard ICC 'vcgt' tag (table or formula) with overflow-safe 64-bit bounds checks.
    /// </summary>
    internal static VcgtParseStatus TryParseVcgtRamp(byte[] data, out ushort[] red, out ushort[] green, out ushort[] blue)
    {
        red = new ushort[256];
        green = new ushort[256];
        blue = new ushort[256];

        if (data == null || data.Length < 132)
            return VcgtParseStatus.Malformed;

        uint ReadU32(long off)
        {
            int o = (int)off;
            return (uint)((data[o] << 24) | (data[o + 1] << 16) | (data[o + 2] << 8) | data[o + 3]);
        }
        ushort ReadU16(long off)
        {
            int o = (int)off;
            return (ushort)((data[o] << 8) | data[o + 1]);
        }

        uint tagCount = ReadU32(128);
        long maxTags = (data.Length - 132L) / 12L;
        long tagLimit = Math.Min((long)tagCount, maxTags);

        long vcgtOff = -1;
        long vcgtSize = 0;
        for (long i = 0; i < tagLimit; i++)
        {
            long entry = 132L + i * 12L;
            if (data[entry] == 'v' && data[entry + 1] == 'c' && data[entry + 2] == 'g' && data[entry + 3] == 't')
            {
                vcgtOff = ReadU32(entry + 4);
                vcgtSize = ReadU32(entry + 8);
                break;
            }
        }

        if (vcgtOff < 0)
            return VcgtParseStatus.NoTag;

        if (vcgtSize < 12 || vcgtOff + 12L > data.Length || vcgtOff + vcgtSize > data.Length)
            return VcgtParseStatus.Malformed;

        uint gammaType = ReadU32(vcgtOff + 8);

        if (gammaType == 0)
        {
            // Table-based VCGT
            if (vcgtSize < 18 || vcgtOff + 18L > data.Length)
                return VcgtParseStatus.Malformed;

            ushort channels = ReadU16(vcgtOff + 12);
            ushort entryCount = ReadU16(vcgtOff + 14);
            ushort entrySize = ReadU16(vcgtOff + 16);
            if (channels < 3 || entryCount < 2 || (entrySize != 1 && entrySize != 2))
                return VcgtParseStatus.Malformed;

            long requiredBytes = 18L + (long)channels * entryCount * entrySize;
            if (requiredBytes > vcgtSize || vcgtOff + requiredBytes > data.Length)
                return VcgtParseStatus.Malformed;

            long tableBase = vcgtOff + 18L;
            ushort SampleChannel(int ch, int idx256)
            {
                double pos = idx256 * (entryCount - 1) / 255.0;
                int lo = (int)Math.Floor(pos);
                int hi = Math.Min(entryCount - 1, lo + 1);
                double frac = pos - lo;

                long chOff = tableBase + (long)ch * entryCount * entrySize;
                double ReadVal(int eIdx)
                {
                    long p = chOff + (long)eIdx * entrySize;
                    return entrySize == 2 ? ReadU16(p) : data[p] * 257.0;
                }
                return (ushort)Math.Clamp(Math.Round(ReadVal(lo) * (1 - frac) + ReadVal(hi) * frac), 0, 65535);
            }

            for (int i = 0; i < 256; i++)
            {
                red[i] = SampleChannel(0, i);
                green[i] = SampleChannel(1, i);
                blue[i] = SampleChannel(2, i);
            }
            return VcgtParseStatus.Parsed;
        }

        if (gammaType == 1)
        {
            // Formula-based VCGT (s15Fixed16Number: gamma, min, max for R, G, B)
            if (vcgtSize < 48 || vcgtOff + 48L > data.Length)
                return VcgtParseStatus.Malformed;

            double ReadFixed(long off) => unchecked((int)ReadU32(off)) / 65536.0;
            double rG = ReadFixed(vcgtOff + 12), rMin = ReadFixed(vcgtOff + 16), rMax = ReadFixed(vcgtOff + 20);
            double gG = ReadFixed(vcgtOff + 24), gMin = ReadFixed(vcgtOff + 28), gMax = ReadFixed(vcgtOff + 32);
            double bG = ReadFixed(vcgtOff + 36), bMin = ReadFixed(vcgtOff + 40), bMax = ReadFixed(vcgtOff + 44);

            if (rG <= 0 || gG <= 0 || bG <= 0 ||
                !double.IsFinite(rG) || !double.IsFinite(gG) || !double.IsFinite(bG) ||
                !double.IsFinite(rMin) || !double.IsFinite(rMax) ||
                !double.IsFinite(gMin) || !double.IsFinite(gMax) ||
                !double.IsFinite(bMin) || !double.IsFinite(bMax))
                return VcgtParseStatus.Malformed;

            static ushort Eval(double x, double g, double mn, double mx)
            {
                double y = mn + (mx - mn) * Math.Pow(x, g);
                if (!double.IsFinite(y)) y = x;
                return (ushort)Math.Clamp(Math.Round(y * 65535.0), 0, 65535);
            }

            for (int i = 0; i < 256; i++)
            {
                double x = i / 255.0;
                red[i] = Eval(x, rG, rMin, rMax);
                green[i] = Eval(x, gG, gMin, gMax);
                blue[i] = Eval(x, bG, bMin, bMax);
            }
            return VcgtParseStatus.Parsed;
        }

        return VcgtParseStatus.Malformed;
    }

    /// <summary>
    /// Parses the standard ICC 'vcgt' tag (table or formula) and applies it immediately via SetDeviceGammaRamp.
    /// If the profile does not contain a 'vcgt' tag, resets to a clean linear ramp.
    /// </summary>
    private static void TryApplyVcgtFromIcc(string gdiName, string iccPath)
    {
        if (string.IsNullOrWhiteSpace(gdiName)) return;
        try
        {
            byte[] data = File.ReadAllBytes(iccPath);
            var status = TryParseVcgtRamp(data, out var red, out var green, out var blue);
            if (status == VcgtParseStatus.NoTag)
            {
                ApplyLinearGammaRamp(gdiName);
                return;
            }
            if (status != VcgtParseStatus.Parsed)
                return;

            var ramp = new RAMP { Red = red, Green = green, Blue = blue };
            IntPtr hdc = CreateDC("DISPLAY", gdiName, null, IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                try { SetDeviceGammaRamp(hdc, ref ramp); }
                finally { DeleteDC(hdc); }
            }
        }
        catch { }
    }
}
