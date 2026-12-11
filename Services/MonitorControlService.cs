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

                    map[uid] = info;
                }
            }
            finally
            {
                if (physArr != null && physCount > 0)
                    DestroyPhysicalMonitors(physCount, physArr);
            }

            return true;
        }, IntPtr.Zero);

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

    public static bool SetBrightness(string gdiName, int physicalIndex, int value)
    {
        bool success = false;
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
                            success = SetMonitorBrightnessWithRetry(arr[physicalIndex].hPhysicalMonitor, (uint)Math.Clamp(value, 0, 100));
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
    /// Populates SavedBrightness and SavedColorProfile on each path from live hardware controls.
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
            p.SavedBrightness = ctrl.BrightnessSupported ? ctrl.BrightnessCurrent : null;
            p.SavedColorProfile = string.IsNullOrWhiteSpace(ctrl.CurrentColorProfile) ? "" : ctrl.CurrentColorProfile;
        }
    }

    /// <summary>
    /// Restores saved brightness (WMI or DDC/CI with ambient-cap scaling awareness) and ICM/ICC color profiles for a profile's paths.
    /// </summary>
    public static int ApplySavedBrightnessAndColor(List<SavedPath> paths)
    {
        if (paths == null || paths.Count == 0) return 0;
        if (!paths.Any(p => p.SavedBrightness.HasValue || p.SavedColorProfile != null)) return 0;

        var controls = ProbeAllActiveControls();
        int appliedCount = 0;

        foreach (var p in paths)
        {
            string uid = DisplayEngine.ExtractUidToken(p.MonitorDevicePath);
            if (string.IsNullOrEmpty(uid) || !controls.TryGetValue(uid, out var ctrl)) continue;

            if (p.SavedBrightness.HasValue && ctrl.BrightnessSupported)
            {
                int desired = Math.Clamp(p.SavedBrightness.Value, 0, 100);
                if (ctrl.IsWmiBrightness)
                {
                    if (TrySetWmiBrightness(desired)) appliedCount++;
                }
                else
                {
                    int ddcTarget = desired;
                    bool rawMode = L10n.Settings.BrightnessRawModeByUid.TryGetValue(uid, out bool rm) && rm;
                    if (!rawMode && L10n.Settings.PersistedBrightnessCaps.TryGetValue(uid, out int cap) && cap > 0 && cap < 100)
                    {
                        ddcTarget = Math.Clamp((int)Math.Round(Math.Min(desired, cap) * 100.0 / cap), 0, 100);
                    }
                    if (SetBrightness(ctrl.GdiName, ctrl.PhysicalIndex, ddcTarget)) appliedCount++;
                }
            }

            if (p.SavedColorProfile != null && !string.IsNullOrEmpty(ctrl.DeviceKey))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(p.SavedColorProfile))
                        ResetColorProfile(ctrl.GdiName, ctrl.DeviceKey);
                    else
                        ApplyColorProfile(ctrl.GdiName, ctrl.DeviceKey, p.SavedColorProfile);
                    appliedCount++;
                }
                catch { }
            }
        }
        return appliedCount;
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
                    // Copying into System32\spool\drivers\color requires UAC elevation if running non-elevated
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -WindowStyle Hidden -Command \"Copy-Item -LiteralPath '{profilePathOrName.Replace("'", "''")}' -Destination '{systemDest.Replace("'", "''")}' -Force\"",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    var proc = Process.Start(psi);
                    proc?.WaitForExit(15000);
                    if (!File.Exists(systemDest))
                        throw new InvalidOperationException(L10n.IsEnglish
                            ? "Could not install profile into Windows Color folder (administrator permission required)."
                            : "未能将颜色配置文件安装到 Windows 颜色目录（需要管理员权限）。");
                }
            }
        }

        WcsSetUsePerUserProfiles(deviceKey, CLASS_MONITOR, true);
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
        WcsSetUsePerUserProfiles(deviceKey, CLASS_MONITOR, false);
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
            if (data.Length < 132) return;

            uint ReadU32(int off) => (uint)((data[off] << 24) | (data[off + 1] << 16) | (data[off + 2] << 8) | data[off + 3]);
            ushort ReadU16(int off) => (ushort)((data[off] << 8) | data[off + 1]);

            uint tagCount = ReadU32(128);
            int vcgtOff = -1, vcgtSize = 0;
            for (int i = 0; i < tagCount && 132 + i * 12 + 12 <= data.Length; i++)
            {
                int entry = 132 + i * 12;
                if (data[entry] == 'v' && data[entry + 1] == 'c' && data[entry + 2] == 'g' && data[entry + 3] == 't')
                {
                    vcgtOff = (int)ReadU32(entry + 4);
                    vcgtSize = (int)ReadU32(entry + 8);
                    break;
                }
            }

            if (vcgtOff < 0 || vcgtOff + 12 > data.Length || vcgtOff + vcgtSize > data.Length)
            {
                ApplyLinearGammaRamp(gdiName);
                return;
            }

            uint gammaType = ReadU32(vcgtOff + 8);
            var ramp = new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };

            if (gammaType == 0 && vcgtOff + 18 <= data.Length)
            {
                // Table-based VCGT
                ushort channels = ReadU16(vcgtOff + 12);
                ushort entryCount = ReadU16(vcgtOff + 14);
                ushort entrySize = ReadU16(vcgtOff + 16);
                if (channels < 3 || entryCount < 2) return;

                int tableBase = vcgtOff + 18;
                ushort SampleChannel(int ch, int idx256)
                {
                    double pos = idx256 * (entryCount - 1) / 255.0;
                    int lo = (int)Math.Floor(pos);
                    int hi = Math.Min(entryCount - 1, lo + 1);
                    double frac = pos - lo;

                    int chOff = tableBase + ch * entryCount * entrySize;
                    double ReadVal(int eIdx)
                    {
                        int p = chOff + eIdx * entrySize;
                        if (p + entrySize > data.Length) return eIdx * 257.0;
                        return entrySize == 2 ? ReadU16(p) : data[p] * 257.0;
                    }
                    return (ushort)Math.Clamp(Math.Round(ReadVal(lo) * (1 - frac) + ReadVal(hi) * frac), 0, 65535);
                }

                for (int i = 0; i < 256; i++)
                {
                    ramp.Red[i] = SampleChannel(0, i);
                    ramp.Green[i] = SampleChannel(1, i);
                    ramp.Blue[i] = SampleChannel(2, i);
                }
            }
            else if (gammaType == 1 && vcgtOff + 48 <= data.Length)
            {
                // Formula-based VCGT (s15Fixed16Number: gamma, min, max for R, G, B)
                double ReadFixed(int off) => (int)ReadU32(off) / 65536.0;
                double rG = ReadFixed(vcgtOff + 12), rMin = ReadFixed(vcgtOff + 16), rMax = ReadFixed(vcgtOff + 20);
                double gG = ReadFixed(vcgtOff + 24), gMin = ReadFixed(vcgtOff + 28), gMax = ReadFixed(vcgtOff + 32);
                double bG = ReadFixed(vcgtOff + 36), bMin = ReadFixed(vcgtOff + 40), bMax = ReadFixed(vcgtOff + 44);

                ushort Eval(double x, double g, double mn, double mx)
                {
                    double y = mn + (mx - mn) * Math.Pow(x, g);
                    return (ushort)Math.Clamp(Math.Round(y * 65535.0), 0, 65535);
                }
                for (int i = 0; i < 256; i++)
                {
                    double x = i / 255.0;
                    ramp.Red[i] = Eval(x, rG, rMin, rMax);
                    ramp.Green[i] = Eval(x, gG, gMin, gMax);
                    ramp.Blue[i] = Eval(x, bG, bMin, bMax);
                }
            }
            else
            {
                return;
            }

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
