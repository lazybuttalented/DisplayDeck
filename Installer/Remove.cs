using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static Package;

internal sealed class Remove
{
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool MoveFileEx(string source, string target, int flags);

    readonly Window window = LoadWindow();
    readonly string root;
    readonly string data;
    readonly bool machine;
    bool busy, finished, removed;
    T Find<T>(string name) where T:class => (T)window.FindName(name);
    TextBlock Label(string name) => Find<TextBlock>(name);
    Button Btn(string name) => Find<Button>(name);
    CheckBox Keep => Find<CheckBox>("Keep");

    static string DataPath(string root)
    {
        string marker = Path.Combine(root,"DisplayDeck.data-path");
        string selected = File.Exists(marker) ? File.ReadAllText(marker).Trim() : "";
        if (selected.Length == 0) return Path.Combine(Folder(Environment.SpecialFolder.ApplicationData),"DisplayDeck");
        if (!Path.IsPathRooted(selected) || selected.Length < 4 || selected[1] != ':' || selected[2] != '\\')
            throw new InvalidDataException(marker);
        return Path.GetFullPath(selected);
    }

    Remove(string directory)
    {
        root = directory;
        machine = Same(directory,InstalledFor(true));
        data = DataPath(root);
        window.Title = Text("卸载 DisplayDeck","Uninstall DisplayDeck");
        ApplyPalette(window);
        window.Activated += (_,__) => ApplyPalette(window);
        Find<Grid>("Modes").Visibility = Visibility.Collapsed;
        Find<Border>("Removal").Visibility = Visibility.Visible;
        Label("Stage").Text = Text("卸载向导","Uninstall");
        Label("Version").Text = "v"+Package.Version;
        Label("Heading").Text = window.Title;
        Label("Intro").Text = Text("将移除应用和快捷方式，保留共享的 .NET 运行时。",
            "The app and its shortcuts will be removed. The shared .NET runtime will remain.");
        Label("Location").Text = data;
        Keep.Content = Text("保留用户文件和配置","Keep user files and settings");
        Keep.Checked += (_,__) => Explain();
        Keep.Unchecked += (_,__) => Explain();
        Explain();
        Btn("Cancel").Content = Text("取消","Cancel");
        Btn("Cancel").Click += (_,__) => window.Close();
        Btn("Go").IsDefault = false;
        Btn("Go").Content = Text("卸载","Uninstall");
        Btn("Go").Background = new SolidColorBrush(Color.FromRgb(220,49,69));
        Btn("Go").Click += (_,__) => Run();
        window.Closing += (_,e) => e.Cancel = busy;
    }

    void Explain()
    {
        Label("DataDetail").Text = Keep.IsChecked == true
            ? Text("保留下方目录中的显示方案、设置、日志及配置备份。","Profiles, settings, logs and backups will be kept in this folder.")
            : Text("卸载时将删除下方目录中的显示方案、设置、日志和配置备份。此操作无法撤销。",
                "Profiles, settings, logs and backups in this folder will be deleted. This cannot be undone.");
    }

    static void ValidateInstall(string directory, bool machine)
    {
        if (!Same(directory,InstalledFor(machine)) || !Same(Assembly.GetExecutingAssembly().Location,Path.Combine(directory,"Uninstall.exe")))
            throw new InvalidOperationException(Text("安装记录与卸载器位置不匹配。","The installation record does not match this uninstaller."));
        CheckDirectory(directory);
    }

    static void CheckDirectory(string directory)
    {
        var dir = new DirectoryInfo(directory);
        if (dir.Parent == null) throw new IOException(directory);
        for (; dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Text("无法清理链接目录。","Cannot clean a linked folder. ") + dir.FullName);
    }

    // The app owns a PID-specific event, including while its main window is hidden in the tray.
    static void StopApp(string directory)
    {
        string target = Path.Combine(directory,"DisplayDeck.exe");
        using (var current = Process.GetCurrentProcess())
        foreach (var process in Process.GetProcessesByName("DisplayDeck"))
        using (process)
        {
            try
            {
                if (process.SessionId != current.SessionId || !Same(process.MainModule.FileName,target)) continue;
                for (int attempt=0; attempt<30 && !process.HasExited; attempt++)
                {
                    if (EventWaitHandle.TryOpenExisting(@"Local\DisplayDeck.Uninstall."+process.Id, out var request))
                    {
                        using(request) request.Set();
                        break;
                    }
                    process.WaitForExit(100);
                }
                if (!process.WaitForExit(30000))
                    throw new TimeoutException(Text("应用仍在处理任务，请稍后重试。","DisplayDeck is still busy. Retry shortly."));
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (Win32Exception) when (process.HasExited) { }
        }
    }

    void Busy(bool value, string message = "")
    {
        busy=value;
        Btn("Go").IsEnabled=Btn("Cancel").IsEnabled=Keep.IsEnabled=!value;
        Find<ProgressBar>("Progress").Visibility=value ? Visibility.Visible : Visibility.Collapsed;
        Label("Notice").Text=message;
        Label("Notice").Visibility=message.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    async void Prepare()
    {
        Busy(true,Text("正在退出 DisplayDeck…","Closing DisplayDeck…"));
        try
        {
            ValidateInstall(root,machine);
            await Task.Run(()=>StopApp(root));
            Busy(false);
        }
        catch(Exception e) { Busy(false,e.Message); }
    }

    // Only named application files are eligible. Never recurse through a user-selected directory.
    static void CleanData(string directory, bool keep)
    {
        if (keep || !Directory.Exists(directory)) return;
        CheckDirectory(directory);
        var owned = new Regex(@"^(?:(?:profiles|settings)(?:\.corrupt-\d{8}-\d{6}(?:\d{3}-[0-9a-f]{32})?)?\.json|displaydeck(?:\.old)?\.log|DisplayDeck\.initial-mode|(?:profiles\.json|settings\.json|DisplayDeck\.initial-mode)(?:\.[0-9a-f]{32})?\.tmp|\.write-test-\d+\.tmp)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var file in Directory.EnumerateFiles(directory))
            if (owned.IsMatch(Path.GetFileName(file)) && (File.GetAttributes(file) & FileAttributes.ReparsePoint)==0)
                File.Delete(file);
        if (Same(directory,Path.Combine(Folder(Environment.SpecialFolder.ApplicationData),"DisplayDeck")) &&
            !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }

    static void CleanInstallTemps(string directory)
    {
        CheckDirectory(directory);
        // The installation folder was empty at setup. Leave unrelated user documents and links alone.
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            if (Path.GetExtension(file).Equals(".tmp",StringComparison.OrdinalIgnoreCase) &&
                (File.GetAttributes(file) & FileAttributes.ReparsePoint)==0)
                File.Delete(file);
        }
        foreach (var stage in Directory.EnumerateDirectories(directory,".setup-*"))
        {
            if (!Guid.TryParseExact(Path.GetFileName(stage).Substring(7),"N",out _)) continue;
            CheckDirectory(stage);
            var previous = Path.Combine(stage,"previous");
            foreach (string folder in new[] {previous,stage})
            {
                if (!Directory.Exists(folder)) continue;
                CheckDirectory(folder);
                foreach (string name in Files) File.Delete(Path.Combine(folder,name));
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
    }

    static string DetachImage(string directory, string destination)
    {
        var self = Path.Combine(directory,"Uninstall.exe");
        var detached = Path.Combine(destination,"DisplayDeck-Uninstall-"+Guid.NewGuid().ToString("N")+".exe");
        File.Move(self,detached);
        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
            return detached;
        }
        catch
        {
            File.Move(detached,self);
            throw;
        }
    }

    // Windows keeps both copies of the wizard mapped until the completion page closes.
    // The helper only removes the one renamed image, never a folder or a wildcard.
    static void ReleaseImage(string detached, int wizardId)
    {
        detached = Path.GetFullPath(detached);
        if (wizardId <= 0 || !Regex.IsMatch(Path.GetFileName(detached), @"^DisplayDeck-Uninstall-[a-f0-9]{32}\.exe\z"))
            throw new InvalidDataException();
        // No file names are interpolated into the command. Only this final operation
        // needs to outlive both processes mapped from the same executable.
        const string cleanup = @"-NoLogo -NoProfile -NonInteractive -Command ""Wait-Process -Id ([int]$env:DISPLAYDECK_UI) -ErrorAction SilentlyContinue;
            for ($i=0; $i -lt 40; $i++) {
                try { [IO.File]::Delete($env:DISPLAYDECK_IMAGE); exit 0 }
                catch { Start-Sleep -Milliseconds 250 }
            }; exit 1""";
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),cleanup)
        {
            UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Environment.SystemDirectory
        };
        info.EnvironmentVariables["DISPLAYDECK_IMAGE"]=detached;
        info.EnvironmentVariables["DISPLAYDECK_UI"]=wizardId.ToString();
        try { using (Process.Start(info)) { } }
        catch (Win32Exception)
        {
            if (!MoveFileEx(detached,null,4)) throw;
        }
    }

    static void RemoveInstallation(string directory, int wizardId, bool machine)
    {
        ValidateInstall(directory,machine);
        if (machine && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException();
        using(var mutex=new Mutex(true,machine ? @"Global\DisplayDeck.Setup" : @"Local\DisplayDeck.Setup.User",out var owned))
        {
            if (!owned) throw new IOException(Text("安装程序正在运行。","Setup is already running."));
            foreach(var file in Files.Where(f=>f!="Uninstall.exe"))
            {
                string path=Path.Combine(directory,file);
                if(File.Exists(path)) using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) { }
            }
            CleanInstallTemps(directory);
            Shortcut(directory,false,false,machine);
            Shortcut(directory,true,false,machine);
            RemovePayload(directory);
            // A running image can only be renamed on its own volume.
            var parent = Directory.GetParent(directory.TrimEnd('\\')).FullName;
            var temp = machine ? Path.Combine(Folder(Environment.SpecialFolder.Windows),"Temp") : Path.GetTempPath();
            var destination = Directory.Exists(temp) && Same(Path.GetPathRoot(temp),Path.GetPathRoot(directory))
                && !Same(temp,directory) ? temp : parent;
            string detached = DetachImage(directory,destination);
            try
            {
                Hive(machine).DeleteSubKey(UninstallKey(machine),false);
            }
            catch
            {
                Directory.CreateDirectory(directory);
                File.Move(detached,Path.Combine(directory,"Uninstall.exe"));
                throw;
            }
            ReleaseImage(detached,wizardId);
        }
    }

    void CleanUserFiles(bool keep)
    {
        var exe = Path.Combine(root,"DisplayDeck.exe");
        using(var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true))
            if (string.Equals(run?.GetValue("DisplayDeck") as string,"\""+exe+"\" --minimized",StringComparison.OrdinalIgnoreCase))
                run.DeleteValue("DisplayDeck",false);
        CleanData(data,keep);
    }

    async void Run()
    {
        if (finished) { window.Close(); return; }
        if (busy) return;
        bool keep = Keep.IsChecked==true;
        Busy(true,Text("正在卸载…","Uninstalling…"));
        try
        {
            if (!removed)
            {
                ValidateInstall(root,machine);
                await Task.Run(()=>StopApp(root));
                if (!keep && Directory.Exists(data)) CheckDirectory(data);
                using(var worker=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,(machine ? "--remove " : "--remove-user ")+Process.GetCurrentProcess().Id)
                    {UseShellExecute=machine,Verb=machine ? "runas" : "",WorkingDirectory=Environment.SystemDirectory}))
                {
                    await Task.Run(()=>worker.WaitForExit());
                    if(worker.ExitCode!=0) throw new IOException(Text("未能移除程序文件，请重试。","Unable to remove the application files. Please retry."));
                }
                removed=true;
            }
            await Task.Run(()=>CleanUserFiles(keep));
            Busy(false);
            Complete(keep);
        }
        catch(Win32Exception ex) when(ex.NativeErrorCode==1223) { Busy(false,Text("已取消授权。","Administrator approval was cancelled.")); }
        catch(Exception e)
        {
            Busy(false,e.Message);
            if(removed)
            {
                Label("Heading").Text=Text("程序已移除，用户数据清理未完成","App removed. Data cleanup incomplete.");
                Btn("Go").Content=Text("重试","Retry");
            }
        }
    }

    void Complete(bool keep)
    {
        finished=true;
        Find<Border>("Removal").Visibility=Label("Heading").Visibility=Label("Intro").Visibility=Btn("Cancel").Visibility=Visibility.Collapsed;
        Find<StackPanel>("Success").Visibility=Visibility.Visible;
        Label("SuccessTitle").Text=Text("卸载成功","Uninstall complete");
        Label("SuccessDetail").Text=keep
            ? Text("已移除 DisplayDeck，用户文件和配置保留在下方目录。","DisplayDeck has been removed. Your files and settings are saved in:")+"\n"+data
            : Text("已移除 DisplayDeck 及其用户文件和配置。","DisplayDeck and its user files and settings have been removed.");
        Btn("Go").Background=new SolidColorBrush(Color.FromRgb(67,74,249));
        Btn("Go").Content=Text("完成","Finish");
        Btn("Go").IsDefault=true;
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            Directory.SetCurrentDirectory(Environment.SystemDirectory);
            if(args.Length==2 && (args[0]=="--remove" || args[0]=="--remove-user") && int.TryParse(args[1],out var wizardId) && wizardId>0)
            {
                RemoveInstallation(directory,wizardId,args[0]=="--remove");
                return 0;
            }
            var app = new Application();
            var wizard = new Remove(directory);
            if(args.Length==1 && args[0]=="--verify")
            {
                wizard.window.ShowActivated=wizard.window.ShowInTaskbar=false;
                wizard.window.Opacity=0;
                wizard.window.ContentRendered += (_,__)=>app.Shutdown(wizard.Keep.ActualWidth>0 ? 0 : 1);
            }
            else wizard.window.Loaded += (_,__) => wizard.Prepare();
            return app.Run(wizard.window);
        }
        catch(Exception ex)
        {
            if(args.Length==0) MessageBox.Show(ex.Message,"DisplayDeck",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
}
