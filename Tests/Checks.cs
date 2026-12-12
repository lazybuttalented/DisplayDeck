using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DisplayDeck;
using DisplayDeck.Models;
using DisplayDeck.Services;

internal static class Checks
{
    static void Assert(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    [STAThread]
    static void Main()
    {
        var dir = Path.Combine(AppContext.BaseDirectory,"test-"+Guid.NewGuid().ToString("N"));
        var marker = Path.Combine(AppContext.BaseDirectory,"DisplayDeck.data-path");
        using (var writer = new StreamWriter(new FileStream(marker,FileMode.CreateNew))) writer.Write(dir);
        try
        {
            Assert(ProfileStore.DataDir == dir, "installed custom data path");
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
            Assert(L10n.CurrentLang=="zh" && L10n.Settings.Theme=="system","settings defaults");
            Assert(!L10n.Settings.LaunchAtStartup, "startup disabled by default");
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
