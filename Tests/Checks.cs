using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DisplayDeck;
using DisplayDeck.Models;
using DisplayDeck.Services;

internal static partial class Checks
{
    static void Assert(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    static byte[] BuildIccWithVcgt(uint tagCountHeader, uint vcgtOff, uint vcgtSize, byte[]? vcgtPayload = null)
    {
        int totalLen = Math.Max(144, vcgtPayload != null ? (int)vcgtOff + vcgtPayload.Length : 144);
        var buf = new byte[totalLen];
        void WriteU32(int off, uint v)
        {
            buf[off] = (byte)(v >> 24);
            buf[off + 1] = (byte)(v >> 16);
            buf[off + 2] = (byte)(v >> 8);
            buf[off + 3] = (byte)v;
        }

        WriteU32(128, tagCountHeader);
        buf[132] = (byte)'v';
        buf[133] = (byte)'c';
        buf[134] = (byte)'g';
        buf[135] = (byte)'t';
        WriteU32(136, vcgtOff);
        WriteU32(140, vcgtSize);
        if (vcgtPayload != null)
            Array.Copy(vcgtPayload, 0, buf, (int)vcgtOff, vcgtPayload.Length);
        return buf;
    }

    static void RunCoreLogicChecks()
    {
        // 1. Exclusive matching for duplicate identical monitor models (P0 2.2)
        var luid = new DisplayEngine.LUID { LowPart = 1, HighPart = 0 };
        var liveTargets = new List<DisplayEngine.LiveTarget>
        {
            new() { AdapterId = luid, AdapterPath = "gpu0", TargetId = 10, MonitorDevicePath = @"\\?\DISPLAY#DEL4123#5&aaa&0&UID1001#{e6f07b5f}" },
            new() { AdapterId = luid, AdapterPath = "gpu0", TargetId = 11, MonitorDevicePath = @"\\?\DISPLAY#DEL4123#5&bbb&0&UID1002#{e6f07b5f}" }
        };
        var savedPaths = new List<SavedPath>
        {
            // Swapped port changed UID from UID9999 -> falls back to model DEL4123
            new() { TargetAdapterPath = "gpu0", TargetId = 10, MonitorDevicePath = @"\\?\DISPLAY#DEL4123#5&old&0&UID9999#{e6f07b5f}" },
            // Exact match on UID1002 should reserve target 11 FIRST so the fallback path binds exclusively to target 10
            new() { TargetAdapterPath = "gpu0", TargetId = 11, MonitorDevicePath = @"\\?\DISPLAY#DEL4123#5&bbb&0&UID1002#{e6f07b5f}" }
        };
        var resolved = DisplayEngine.ResolveLiveTargets(savedPaths, liveTargets);
        Assert(resolved.Count == 2 && resolved[0].Live.TargetId == 10 && resolved[1].Live.TargetId == 11, "exclusive matching prevents duplicate model collision");

        // 2. Active target mode reuse check when refresh rate / scaling changes (P0 2.1)
        var activeTarget = new DisplayEngine.LiveTarget
        {
            AdapterId = luid,
            TargetId = 10,
            IsActive = true,
            ActiveTargetInfo = new DisplayEngine.DISPLAYCONFIG_PATH_TARGET_INFO
            {
                refreshRate = new DisplayEngine.DISPLAYCONFIG_RATIONAL { Numerator = 60000, Denominator = 1000 },
                scaling = 1
            },
            ActiveTargetMode = new DisplayEngine.DISPLAYCONFIG_TARGET_MODE
            {
                targetVideoSignalInfo = new DisplayEngine.DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                {
                    activeSize = new DisplayEngine.DISPLAYCONFIG_2DREGION { cx = 3840, cy = 2160 }
                }
            }
        };
        var samePath = new SavedPath { RefreshNum = 60000, RefreshDen = 1000, Scaling = 1, ActiveCx = 3840, ActiveCy = 2160 };
        var higherHzPath = new SavedPath { RefreshNum = 144000, RefreshDen = 1000, Scaling = 1, ActiveCx = 3840, ActiveCy = 2160 };
        var diffScalingPath = new SavedPath { RefreshNum = 60000, RefreshDen = 1000, Scaling = 2, ActiveCx = 3840, ActiveCy = 2160 };
        Assert(DisplayEngine.ShouldReuseActiveTargetMode(samePath, activeTarget, luid, 10), "reuses active target mode when signal matches");
        Assert(!DisplayEngine.ShouldReuseActiveTargetMode(higherHzPath, activeTarget, luid, 10), "applies saved target mode when refresh rate changes");
        Assert(!DisplayEngine.ShouldReuseActiveTargetMode(diffScalingPath, activeTarget, luid, 10), "applies saved target mode when scaling changes");

        // 3. ICC vcgt parsing & integer-overflow / malformed bounds protection (P0 2.4)
        var overflowIcc = BuildIccWithVcgt(1, 0x7FFFFFF0u, 0x100u);
        Assert(MonitorControlService.TryParseVcgtRamp(overflowIcc, out _, out _, out _) == MonitorControlService.VcgtParseStatus.Malformed, "vcgt rejects 32-bit offset+size overflow");

        var hugeTagCountIcc = new byte[144];
        hugeTagCountIcc[128] = 0xFF; hugeTagCountIcc[129] = 0xFF; hugeTagCountIcc[130] = 0xFF; hugeTagCountIcc[131] = 0xFF;
        Assert(MonitorControlService.TryParseVcgtRamp(hugeTagCountIcc, out _, out _, out _) == MonitorControlService.VcgtParseStatus.NoTag, "vcgt clamps huge tagCount safely");

        // Valid 8-bit table (3 channels, 2 entries, entrySize=1)
        var tablePayload = new byte[18 + 6];
        tablePayload[13] = 3; // channels=3
        tablePayload[15] = 2; // entryCount=2
        tablePayload[17] = 1; // entrySize=1
        tablePayload[18] = 0; tablePayload[19] = 255; // R: 0..255
        tablePayload[20] = 0; tablePayload[21] = 128; // G: 0..128
        tablePayload[22] = 0; tablePayload[23] = 64;  // B: 0..64
        var validTableIcc = BuildIccWithVcgt(1, 144, (uint)tablePayload.Length, tablePayload);
        Assert(MonitorControlService.TryParseVcgtRamp(validTableIcc, out var r8, out var g8, out var b8) == MonitorControlService.VcgtParseStatus.Parsed
            && r8[255] == 65535 && g8[255] == 128 * 257 && b8[255] == 64 * 257, "vcgt parses valid 8-bit table");

        // Invalid entrySize=3
        var badEntrySize = (byte[])tablePayload.Clone();
        badEntrySize[17] = 3;
        Assert(MonitorControlService.TryParseVcgtRamp(BuildIccWithVcgt(1, 144, (uint)badEntrySize.Length, badEntrySize), out _, out _, out _) == MonitorControlService.VcgtParseStatus.Malformed, "vcgt rejects invalid entrySize");

        // Valid formula VCGT (gamma=1.0, min=0.0, max=1.0 -> 0x00010000)
        var formulaPayload = new byte[48];
        formulaPayload[11] = 1; // gammaType=1
        for (int ch = 0; ch < 3; ch++)
        {
            int b = 12 + ch * 12;
            formulaPayload[b + 1] = 1; // gamma = 1.0
            formulaPayload[b + 9] = 1; // max = 1.0
        }
        Assert(MonitorControlService.TryParseVcgtRamp(BuildIccWithVcgt(1, 144, 48, formulaPayload), out var rf, out _, out _) == MonitorControlService.VcgtParseStatus.Parsed
            && rf[0] == 0 && rf[255] == 65535, "vcgt parses valid formula ramp");

        // Invalid formula with gamma=0
        var zeroGammaPayload = (byte[])formulaPayload.Clone();
        zeroGammaPayload[13] = 0;
        Assert(MonitorControlService.TryParseVcgtRamp(BuildIccWithVcgt(1, 144, 48, zeroGammaPayload), out _, out _, out _) == MonitorControlService.VcgtParseStatus.Malformed, "vcgt rejects non-positive formula gamma");

        // 4. DDC/CI brightness range mapping (P1 3.4)
        Assert(MonitorControlService.MapBrightnessPercentToHardware(50, 0, 100) == 50, "brightness 0..100 identity");
        Assert(MonitorControlService.MapBrightnessPercentToHardware(100, 0, 255) == 255, "brightness 0..255 max mapping");
        Assert(MonitorControlService.MapHardwareToBrightnessPercent(128, 0, 255) == 50, "brightness 0..255 reverse percent");

        // 5. Global hotkey modifier validation (P1 3.5)
        Assert(!WindowPlacementService.IsValidGlobalHotkey(0, Key.A), "hotkey rejects bare letter");
        Assert(!WindowPlacementService.IsValidGlobalHotkey(0, Key.D1), "hotkey rejects bare digit");
        Assert(WindowPlacementService.IsValidGlobalHotkey(0, Key.F9), "hotkey allows function key");
        Assert(WindowPlacementService.IsValidGlobalHotkey(0x0003, Key.Right), "hotkey allows Ctrl+Alt+Right");

        // 6. Startup color profile reload resolution priority (matched profile > preferred > live WCS)
        var matchedColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["UID1"] = "ProfileA.icm" };
        var prefColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["UID1"] = "PrefA.icm", ["UID2"] = "PrefB.icc" };
        Assert(MonitorControlService.ResolveColorProfileForReload("UID1", matchedColors, prefColors, "LiveA.icm") == "ProfileA.icm", "startup color reload prefers matched profile");
        Assert(MonitorControlService.ResolveColorProfileForReload("UID2", matchedColors, prefColors, "LiveB.icm") == "PrefB.icc", "startup color reload falls back to saved preference");
        Assert(MonitorControlService.ResolveColorProfileForReload("UID3", matchedColors, prefColors, "LiveC.icm") == "LiveC.icm", "startup color reload falls back to live WCS profile");
        Assert(MonitorControlService.ResolveColorProfileForReload("UID4", matchedColors, prefColors, "") == null, "startup color reload skips monitors without profile");

        // 7. Wallpaper auto-fit (9x16 portrait) & magnetic snap math
        var portraitMon = new Rect(3840, 0, 2160, 3840);
        var fitPortrait = WallpaperService.ComputeAutoFitRect(portraitMon, 3840, 2160, cover: true);
        Assert(Math.Abs(fitPortrait.Height - 3840) < 0.01 && fitPortrait.Width > 2160
            && Math.Abs((fitPortrait.Left + fitPortrait.Width / 2.0) - (portraitMon.Left + portraitMon.Width / 2.0)) < 0.01,
            "wallpaper cover auto-fit centers on 9x16 portrait screen");

        var snapCorner = WallpaperService.ComputeSnappedMove(new Rect(3845, 4, 2160, 3840), [portraitMon], threshold: 10);
        Assert(Math.Abs(snapCorner.X - 3840) < 0.01 && Math.Abs(snapCorner.Y - 0) < 0.01 && snapCorner.GuideX == 3840 && snapCorner.GuideY == 0,
            "wallpaper drag snaps to monitor corner");

        var snapCenter = WallpaperService.ComputeSnappedMove(new Rect(3840 + 580 + 4, 960 - 5, 1000, 1920), [portraitMon], threshold: 10);
        Assert(Math.Abs((snapCenter.X + 500) - (3840 + 1080)) < 0.01 && Math.Abs((snapCenter.Y + 960) - 1920) < 0.01,
            "wallpaper drag snaps to monitor center midpoint");

        var resized = WallpaperService.ComputeSnappedResize(new Rect(0, 0, 1000, 500), "BR", 200, 90, aspectRatio: 2.0, minWidth: 100, maxWidth: 4000, [new Rect(0, 0, 1920, 1080)], snapEnabled: false, snapThreshold: 10);
        Assert(Math.Abs(resized.Rect.Left) < 0.01 && Math.Abs(resized.Rect.Top) < 0.01 && Math.Abs(resized.Rect.Width / resized.Rect.Height - 2.0) < 0.001,
            "wallpaper corner resize locks aspect ratio and opposite anchor");

        // 7b. Wallpaper cross-screen spanning, Windows position rect, and layer Z-order
        var mon1 = new WallpaperMonitorInfo { Index = 1, GdiName = @"\\.\DISPLAY1", Left = -3840, Top = 0, Right = 0, Bottom = 2160 };
        var mon2 = new WallpaperMonitorInfo { Index = 2, GdiName = @"\\.\DISPLAY2", Left = 0, Top = 0, Right = 3840, Bottom = 2160, IsPrimary = true };
        var mon3 = new WallpaperMonitorInfo { Index = 3, GdiName = @"\\.\DISPLAY3", Left = 3840, Top = -840, Right = 6000, Bottom = 3000 };
        var threeMons = new List<WallpaperMonitorInfo> { mon1, mon2, mon3 };

        var layerA = new WallpaperLayer { OwnerGdiName = mon1.GdiName, AllowCrossScreen = false, X = -3840, Y = 0, Width = 5000, Height = 2160 };
        var layerB = new WallpaperLayer { OwnerGdiName = mon2.GdiName, AllowCrossScreen = false, X = 0, Y = 0, Width = 3840, Height = 2160 };
        var layerC = new WallpaperLayer { OwnerGdiName = mon3.GdiName, AllowCrossScreen = true, X = 2800, Y = -400, Width = 3200, Height = 3000 };

        Assert(WallpaperService.LayerAppliesToMonitor(layerA, mon1) && !WallpaperService.LayerAppliesToMonitor(layerA, mon2),
            "single-screen wallpaper clips to owner monitor even when overhanging");
        layerA.AllowCrossScreen = true;
        Assert(WallpaperService.LayerAppliesToMonitor(layerA, mon1) && WallpaperService.LayerAppliesToMonitor(layerA, mon2) && !WallpaperService.LayerAppliesToMonitor(layerA, mon3),
            "cross-screen wallpaper spans into adjacent intersecting monitor");
        Assert(WallpaperService.GetCoveredMonitors(layerC, threeMons).Select(m => m.Index).SequenceEqual([2, 3]),
            "cross-screen monitor 3 layer covers displays 2 and 3");

        var zLayers = new List<WallpaperLayer> { layerB, layerC, layerA };
        Assert(WallpaperService.MoveLayerOrder(zLayers, layerB, +1) && zLayers[1] == layerB && zLayers[2] == layerA,
            "layer move up advances z-order by one");
        Assert(WallpaperService.MoveLayerToEdge(zLayers, layerB, toTop: true) && zLayers[^1] == layerB,
            "layer move to top brings layer to front");
        Assert(WallpaperService.MoveLayerToEdge(zLayers, layerB, toTop: false) && zLayers[0] == layerB,
            "layer move to bottom sends layer to back");

        var posCenter = WallpaperService.ComputeWindowsPositionRect(mon2.Bounds, 1000, 500, 0);
        Assert(Math.Abs(posCenter.Left - 1420) < 0.01 && Math.Abs(posCenter.Top - 830) < 0.01 && Math.Abs(posCenter.Width - 1000) < 0.01,
            "windows DWPOS_CENTER centers native image size");
        var posFit = WallpaperService.ComputeWindowsPositionRect(mon2.Bounds, 1000, 1000, 3);
        Assert(Math.Abs(posFit.Height - 2160) < 0.01 && Math.Abs(posFit.Width - 2160) < 0.01,
            "windows DWPOS_FIT fits image cleanly inside monitor");
        var posStretch = WallpaperService.ComputeWindowsPositionRect(mon2.Bounds, 1000, 1000, 2);
        Assert(posStretch == mon2.Bounds, "windows DWPOS_STRETCH fills monitor bounds exactly");

        // 8. Display alignment ruler math (vertical 16:9 + 9:16, horizontal stacked, inverse tick & cloned primary normalization)
        var refLand = new Rect(0, 0, 3840, 2160);
        var tgtPort = new Rect(3840, -1117, 2160, 3840);
        Assert(DisplayAlignService.DetectPreferredAxis(refLand, tgtPort) == AlignAxis.Vertical, "align detects side-by-side vertical axis");
        Assert(DisplayAlignService.DetectPreferredAxis(refLand, new Rect(0, -2160, 3840, 2160)) == AlignAxis.Horizontal, "align detects stacked horizontal axis");

        var posZero = DisplayAlignService.ComputeAlignedPosition(refLand, tgtPort, AlignAxis.Vertical, 0);
        Assert(posZero.NewLeft == 3840 && posZero.NewTop == -840, "align tick 0 centers portrait on landscape");

        var posPlus25 = DisplayAlignService.ComputeAlignedPosition(refLand, tgtPort, AlignAxis.Vertical, 25);
        Assert(posPlus25.NewTop == 120, "align tick +25 shifts portrait down so +25 meets ref 0");

        var posMinus25 = DisplayAlignService.ComputeAlignedPosition(refLand, tgtPort, AlignAxis.Vertical, -25);
        Assert(posMinus25.NewTop == -1800, "align tick -25 shifts portrait up so -25 meets ref 0");

        double invTick = DisplayAlignService.ComputeCurrentTickAtReferenceZero(refLand, new Rect(3840, 120, 2160, 3840), AlignAxis.Vertical);
        Assert(Math.Abs(invTick - 25.0) < 0.1, "align inverse tick matches +25");

        var movedClonePaths = DisplayAlignService.BuildMovedPaths(
            [
                new SavedPath { SrcPosX = 0, SrcPosY = 0 },
                new SavedPath { SrcPosX = -3840, SrcPosY = 0 },
                new SavedPath { SrcPosX = -3840, SrcPosY = 0 }
            ],
            oldTargetLeft: -3840, oldTargetTop: 0, newTargetLeft: -3840, newTargetTop: 240);
        Assert(movedClonePaths[0].SrcPosY == 0 && movedClonePaths[1].SrcPosY == 240 && movedClonePaths[2].SrcPosY == 240,
            "align moves cloned output group together");
    }

    [STAThread]
    static void Main()
    {
        RunCoreLogicChecks();
        RunRegressionChecks();

        var dir = Path.Combine(AppContext.BaseDirectory,"test-"+Guid.NewGuid().ToString("N"));
        var marker = Path.Combine(AppContext.BaseDirectory,"DisplayDeck.data-path");
        using (var writer = new StreamWriter(new FileStream(marker,FileMode.CreateNew))) writer.Write(dir);
        try
        {
            Assert(ProfileStore.DataDir == dir, "installed custom data path");
            RunFileChecks(dir);
            var p = new DisplayProfile { Name = "A", Paths = [new SavedPath { SourceId=42 }] };
            ProfileStore.SaveCustomProfiles([p, .. ProfileStore.GetUniversalPresets()]);
            Assert(ProfileStore.LoadCustomProfiles().Single().Paths.Single().SourceId == 42, "round trip without presets");
            File.WriteAllText(ProfileStore.ProfilesPath,"[{\"Paths\":null}]");
            Assert(ProfileStore.LoadCustomProfiles().Count==0 && Directory.GetFiles(dir,"*.corrupt-*.json").Length==1, "invalid profile backup");
            Parallel.For(0,20,i => ProfileStore.WriteAllTextAtomic(Path.Combine(dir,"test.txt"),new string((char)('a'+i),8192)));
            string saved = File.ReadAllText(Path.Combine(dir,"test.txt"));
            Assert(saved.Length==8192 && saved.Distinct().Count()==1 && !Directory.EnumerateFiles(dir,"*.tmp").Any(),"concurrent atomic writes");
            File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"Language\":null,\"Theme\":null}");
            L10n.Load();
            Assert(L10n.CurrentLang==L10n.DefaultLanguage && L10n.Settings.Theme=="system","settings defaults");
            Assert(!L10n.Settings.LaunchAtStartup, "startup disabled by default");
            Assert(!L10n.Settings.ReloadColorProfilesOnStartup, "startup color reload disabled by default");
            L10n.Settings.ReloadColorProfilesOnStartup = true;
            L10n.Settings.PreferredColorProfilesByUid["UID100"] = "Sample.icm";
            L10n.Save();
            L10n.Load();
            Assert(L10n.Settings.ReloadColorProfilesOnStartup && L10n.Settings.PreferredColorProfilesByUid["UID100"] == "Sample.icm", "startup color reload preference round trip");
            var matches = typeof(StartupService).GetMethod("IsCurrentApp", BindingFlags.Static|BindingFlags.NonPublic)!;
            Assert(!(bool)matches.Invoke(null, ["\"C:\\old\\DisplayDeck.exe\" --minimized"])! &&
                (bool)matches.Invoke(null, [$"\"{Environment.ProcessPath}\" --minimized"])!, "startup scoped to active installation");
            var pending = Path.Combine(dir,"DisplayDeck.initial-mode");
            L10n.Settings.Theme = "dark";
            L10n.Save();
            File.WriteAllText(pending,"minimal");
            L10n.Load();
            Assert(L10n.Settings.DisplayMode=="minimal" && !File.Exists(pending) && L10n.Settings.Theme=="dark","initial mode preserves preferences");
            L10n.Settings.DisplayMode = "regular";
            L10n.Save();
            L10n.Load();
            Assert(L10n.Settings.DisplayMode=="regular","mode remains editable");
            using (var instance = new SingleInstanceService())
            using (var received = new ManualResetEventSlim())
            {
                typeof(SingleInstanceService).GetMethod("ListenForUninstall", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(instance, [new Action(received.Set)]);
                using var request = EventWaitHandle.OpenExisting($@"Local\DisplayDeck.Uninstall.{Environment.ProcessId}");
                request.Set();
                Assert(received.Wait(TimeSpan.FromSeconds(3)), "application receives uninstall signal");
            }
            var app = new App();
            app.InitializeComponent();
            var w = new MainWindow([p]);
            RunWallpaperUiChecks(dir);
            foreach(var item in new[]{("zh","查看版本号","light"),("en","Show version","dark")})
            {
                L10n.Settings.Language = item.Item1;
                ThemeService.ApplyTheme(item.Item3);
                typeof(MainWindow).GetMethod("ApplyLanguageToStaticUi",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(w,null);
                var btn = (Button)w.FindName("VersionBtn");
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert((string)btn.ToolTip == item.Item2 && ((TextBlock)w.FindName("ToastText")).Text.StartsWith("DisplayDeck v"),"WPF " + item.Item1 + " " + item.Item3);
            }
            w.ExitApplication();
        }
        finally
        {
            File.Delete(marker);
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }
}
