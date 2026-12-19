using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DisplayDeck;
using DisplayDeck.Models;
using DisplayDeck.Services;

internal static partial class Checks
{
    private sealed class ManualClock : TimeProvider, ITimer
    {
        private Action? tick;
        private long now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
        {
            tick = () => callback(state);
            return this;
        }
        public void Expire()
        {
            now += DisplaySwitch.Timeout.Ticks;
            tick?.Invoke();
        }
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;
        public void Dispose() => tick = null;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    static void RunRegressionChecks()
    {
        var saved = new SavedPath { MonitorDevicePath = "DISPLAY#TEST#1&UID111", SrcWidth = 1920,
            SrcHeight = 1080, RefreshNum = 60, RefreshDen = 1 };
        var live = saved.Copy();
        live.RefreshNum = 144;
        var a = new DisplayProfile { Id = "A", Paths = [saved] };
        var b = new DisplayProfile { Id = "B", Paths = [saved.Copy()] };
        Assert(DisplayEngine.DetectMatchingProfileId([a], [live]) == null, "144 Hz does not activate 60 Hz");
        live.RefreshNum = 5994;
        live.RefreshDen = 100;
        Assert(DisplayEngine.DetectMatchingProfileId([a], [live]) == "A", "59.94 Hz tolerance");
        Assert(DisplayEngine.MatchProfiles([a,b], [live]).Kind == DisplayEngine.MatchKind.Ambiguous &&
            DisplayEngine.DetectMatchingProfileId([b,a], [live]) == null, "ambiguous layouts independent of order");
        live.SrcPosX = 1920;
        Assert(DisplayEngine.MatchProfiles([a],[live]).Kind == DisplayEngine.MatchKind.Similar, "different positions not exact");
        var second = saved.Copy();
        second.MonitorDevicePath = "DISPLAY#NEXT#2&UID222";
        var distinct = second.Copy();
        distinct.SourceId++;
        Assert(DisplayEngine.DetectMatchingProfileId([new DisplayProfile {Paths=[saved,second]}], [saved,distinct]) == null,
            "clone and extend distinct");
        var target = new DisplayEngine.LiveTarget { MonitorDevicePath = saved.MonitorDevicePath, TargetId = 1 };
        var wrong = new DisplayEngine.LiveTarget { MonitorDevicePath = second.MonitorDevicePath, TargetId = 1 };
        var right = new DisplayEngine.LiveTarget { MonitorDevicePath = saved.MonitorDevicePath, TargetId = 2 };
        Assert(DisplayEngine.MatchHdr(target, [wrong,right]) == right && DisplayEngine.MatchHdr(target,[right,wrong]) == right,
            "HDR path wins over stale target ID");
        Assert(DisplayEngine.MatchHdr(target,[wrong]) == null && DisplayEngine.MatchHdr(target,[right,right]) == null,
            "HDR conflicting and ambiguous identity skipped");
        wrong.MonitorDevicePath = "";
        wrong.AdapterId.LowPart = 2;
        Assert(DisplayEngine.MatchHdr(target,[wrong]) == null, "HDR fallback requires matching adapter");
        Assert(!DisplayAlignService.SameDevices([saved],[second]), "alignment reset rejects swapped screen");
        var screen = new WallpaperMonitorInfo { GdiName="screen", DesktopWallpaperMonitorId="A", Right=1200 };
        var changed = new WallpaperMonitorInfo { GdiName="screen", DesktopWallpaperMonitorId="B", Right=1200 };
        Assert(!WallpaperService.SameScreens([screen],[changed]), "changed display at same coordinates invalidates preview");

        int restored = 0;
        var clock = new ManualClock();
        using (var change = new DisplaySwitch(() => restored++, clock))
        {
            change.Revert().GetAwaiter().GetResult();
            Assert(restored == 0, "pre-commit failure never restores");
        }
        using (var change = new DisplaySwitch(() => restored++, clock))
        {
            change.Commit();
            clock.Expire();
            var first = change.Revert();
            first.GetAwaiter().GetResult();
            Assert(!change.Keep() && first == change.Revert() && restored == 1, "timeout and exit restore only once");
        }
        using (var change = new DisplaySwitch(() => restored++, clock))
        {
            change.Commit();
            Assert(change.Keep(), "confirm before timeout");
            clock.Expire();
            change.Revert().GetAwaiter().GetResult();
            Assert(restored == 1, "accepted change survives timeout");
        }
        using (var change = new DisplaySwitch(() => restored++, clock))
        {
            change.Commit();
            change.Revert().GetAwaiter().GetResult();
            Assert(restored == 2, "post-commit exception restores");
        }

        var result = WallpaperService.WriteScreens([("A","newA","A"), ("B","newB","B")],
            id => "new" + id, (id, _) => { if (id == "B") throw new IOException("B"); });
        Assert(result.Applied == 1 && result.Issues.Count == 1, "wallpaper reports partial write");
        var missing = WallpaperService.WriteScreens([("","path","A"), ("B","new","B")], _ => "old",
            (id, _) => Assert(id == "B","no global write for missing ID"));
        Assert(missing.Applied == 0 && missing.Issues.Count == 2, "unconfirmed wallpaper is not success");
        var media = new MonitorControlService.MediaResult();
        media.Record("brightness", true);
        media.Record("ICC", false);
        Assert(media.Applied == 1 && media.Issues.Single() == "ICC", "partial hardware result");
        DisplayProfile Hotkey(string name, uint key) => new() { Name = name, HotkeyVk = key, HotkeyMods = 3 };
        var imported = new List<DisplayProfile> { Hotkey("a",65), Hotkey("b",65), Hotkey("c",66) };
        var removed = MainWindow.FilterImportedHotkeys(imported, (_,vk) => vk == 66);
        Assert(removed.SequenceEqual(["b","c"]) && imported[0].HotkeyVk == 65 && imported[1].HotkeyVk == 0,
            "duplicate and previously assigned shortcuts skipped");
        TestBrightnessAsync().GetAwaiter().GetResult();
    }

    static async Task TestBrightnessAsync()
    {
        var queue = new BrightnessQueue();
        int hardware = 0, measurements = 0;
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Send(int target, bool success) => queue.SendAsync(() => {
            if (success) hardware = target;
            return Task.FromResult(success);
        }, _ => {}, () => Task.FromResult<int?>(hardware), _ => measurements++, () => true,
            () => target == 40 ? delay.Task : Task.CompletedTask);
        var first = Send(40,true);
        await Send(80,true);
        delay.SetResult();
        await first;
        Assert(hardware == 80 && measurements == 1 && !queue.Busy, "last slider value wins during read delay");
        await Send(30,false);
        Assert(hardware == 80 && measurements == 1, "failed write skips cap learning");
        await Send(30,true);
        Assert(hardware == 30 && measurements == 2, "failed brightness is retryable");
        var read = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = queue.SendAsync(() => Task.FromResult(true), _ => {}, () => read.Task, _ => measurements++,
            () => true, () => Task.CompletedTask);
        var newest = Send(90,true);
        read.SetResult(10);
        await Task.WhenAll(pending, newest);
        Assert(hardware == 90 && measurements == 3, "input during hardware read suppresses stale result");
    }

    static void RunWallpaperUiChecks(string dir)
    {
        var monitor = new WallpaperMonitorInfo { Index=1, GdiName="test", IsPrimary=true, Right=160, Bottom=90 };
        var image = System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,
            System.Windows.Media.PixelFormats.Bgra32,null,new byte[] {10,20,30,255},4);
        image.Freeze();
        var layer = new WallpaperLayer { Image=image, Width=160, Height=90, OwnerGdiName="test" };
        var path = Path.Combine(dir,"render.png");
        WallpaperService.RenderMonitorWallpaperPng(monitor,[layer],path);
        var decoded = WallpaperService.LoadImageFrozen(path);
        Assert(decoded.IsFrozen && decoded.PixelWidth == 160 && decoded.PixelHeight == 90, "WPF wallpaper PNG round trip");
        var editor = new WallpaperDialog(false, [monitor]);
        editor.LoadTestLayers([layer]);
        var reload = (System.Windows.Controls.Button)editor.FindName("ReloadCurrentBtn");
        var clear = (System.Windows.Controls.Button)editor.FindName("ClearAllBtn");
        var delayed = new TaskCompletionSource<List<WallpaperLayer>>();
        var pending = editor.LoadCurrentWallpapersAsync(false, () => delayed.Task);
        Assert(!reload.IsEnabled && clear.IsEnabled, "reload keeps original layers pending completion");
        clear.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        delayed.SetResult([layer]);
        Assert(pending.IsCompletedSuccessfully && reload.IsEnabled && !clear.IsEnabled, "clear cancels stale wallpaper load");
        editor.Close();
    }

    static void RunFileChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        string key = WallpaperService.DeviceKey("screen");
        string path = Path.Combine(dir,$"display_{key}_{Guid.NewGuid():N}.png");
        Assert(!WallpaperService.CanClean(path,dir,key,[path]) && WallpaperService.CanClean(path,dir,key,[]) &&
            !WallpaperService.CanClean(path,dir,"another",[]), "wallpaper cleanup excludes referenced and foreign files");
        var x = Path.Combine(dir,"x.icc");
        var y = Path.Combine(dir,"y.icc");
        File.WriteAllText(x,"one");
        File.WriteAllText(y,"two");
        bool conflict = false;
        try { MonitorControlService.CheckSameProfile(x,y); } catch (IOException) { conflict = true; }
        Assert(conflict,"reject different ICC content with identical length");
        File.WriteAllText(y,"one");
        MonitorControlService.CheckSameProfile(x,y);
        var file = Path.Combine(dir,"import.json");
        File.WriteAllText(file,"[{\"Name\":\"demo\",\"Paths\":[{\"SrcWidth\":1920,\"SrcHeight\":1080,\"SavedBrightness\":101}]}]");
        bool rejected = false;
        try { ProfileStore.ImportFromFile(file); } catch (InvalidDataException) { rejected = true; }
        Assert(rejected,"invalid imported brightness rejected");
        string settings = Path.Combine(dir,"settings.json");
        Directory.CreateDirectory(settings);
        bool notified = false;
        L10n.RetrySave = _ => { notified = true; return false; };
        try { Assert(!L10n.Save() && notified,"settings write failure is visible"); }
        finally { Directory.Delete(settings); L10n.RetrySave = null; }
        Assert(L10n.Save(),"settings retry succeeds");
    }
}
