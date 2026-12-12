using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static Package;
using Forms = System.Windows.Forms;

internal sealed class Wizard
{
    readonly Window window;
    readonly string defaultData = Path.Combine(Folder(Environment.SpecialFolder.ApplicationData),"DisplayDeck");
    enum Page { Welcome, Layout, Scope, Location }
    Page page;
    bool busy, finished;
    sealed class Choice
    {
        internal string Path, Data;
        internal bool Desktop;
    }
    readonly Choice[] choices = new Choice[3];
    int Scope => Portable ? 2 : UI<RadioButton>("Standard").IsChecked==true ? 1 : 0;

    T UI<T>(string name) where T:class => (T)window.FindName(name);
    Button Btn(string name) => UI<Button>(name);
    TextBlock Label(string name) => UI<TextBlock>(name);
    TextBox Box(string name) => UI<TextBox>(name);
    bool Portable => UI<RadioButton>("Portable").IsChecked == true;

    Wizard()
    {
        window = LoadWindow();
        Label("Stage").Visibility = Visibility.Collapsed;
        Label("WelcomeTitle").Text = Text("欢迎使用 DisplayDeck","Welcome to DisplayDeck");
        Label("WelcomeHint").Text = Text("保存常用的多屏布局，一键切换工作、游戏和演示场景。","Save your favorite monitor layouts and switch between work, gaming and presentations with one click.");
        Label("CurrentTitle").Text = Text("仅为当前用户安装","Just for me");
        Label("CurrentHint").Text = Text("仅供此账户使用。默认目录无需管理员权限。","For this account. No admin rights needed in the default folder.");
        Label("StandardTitle").Text = Text("为所有用户安装","All users");
        Label("StandardHint").Text = Text("此电脑的所有账户可用。需要管理员权限。","For everyone on this PC. Requires administrator approval.");
        Label("PortableTitle").Text = Text("独立便携版","Portable");
        Label("PortableHint").Text = Text("内置运行时，解压即可离线使用。","Extract and run offline with the included runtime.");
        foreach (var name in new[]{"Current","Standard","Portable"})
            UI<RadioButton>(name).SetValue(System.Windows.Automation.AutomationProperties.NameProperty,Label(name+"Title").Text);
        Label("Version").Text = "v"+Package.Version;
        Label("RegularTitle").Text = Text("常规模式","Regular mode");
        Label("MinimalTitle").Text = Text("极简模式","Minimal mode");
        Label("RegularHint").Text = Text("查看显示器状态，管理和切换显示方案。","View monitor status, manage profiles and switch layouts.");
        Label("MinimalHint").Text = Text("隐藏侧栏，直接从横排卡片切换显示方案。","Hide the sidebar and switch profiles from a compact row of cards.");
        UI<RadioButton>("Regular").SetValue(System.Windows.Automation.AutomationProperties.NameProperty,Label("RegularTitle").Text);
        UI<RadioButton>("Minimal").SetValue(System.Windows.Automation.AutomationProperties.NameProperty,Label("MinimalTitle").Text);
        Btn("Back").Content = Text("上一步","Back");
        Btn("Back").Click += (_,__) => { if (!busy && page!=Page.Welcome) Navigate(false); };
        Label("DataLabel").Text = Text("用户数据  ·  显示方案、设置和日志","User data  ·  Profiles, settings and logs");
        Btn("PickApp").Content = Btn("PickData").Content = Text("浏览","Browse");
        Btn("Cancel").Content = Text("取消","Cancel");
        Btn("RuntimeLink").Content = Text("下载运行时","Get runtime");
        UI<CheckBox>("PortableDesktop").Content = UI<CheckBox>("Desktop").Content = Text("创建桌面快捷方式","Create a desktop shortcut");
        for (int i=0;i<2;i++)
        {
            bool machine=i==1;
            string installed=InstalledFor(machine);
            string path=installed ?? (machine ? Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles),"DisplayDeck")
                : Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData),"Programs","DisplayDeck"));
            string marker=Path.Combine(path,"DisplayDeck.data-path");
            string data=installed!=null && File.Exists(marker) ? File.ReadAllText(marker).Trim() : "";
            choices[i]=new Choice { Path=path, Data=data.Length==0 ? defaultData : data,
                Desktop=installed==null || File.Exists(Link(true,machine)) };
        }
        choices[2]=new Choice { Path=Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory),"DisplayDeck Portable") };
        Btn("PickApp").Click += (_,__) => Browse("AppPath");
        Btn("PickData").Click += (_,__) => Browse("DataPath");
        Btn("Cancel").Click += (_,__) => window.Close();
        Btn("Go").Click += (_,__) => Run();
        Btn("RuntimeLink").Click += (_,__) =>
        {
            try { Process.Start(new ProcessStartInfo("https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"){UseShellExecute=true}); }
            catch(Exception e) { Notice(e.Message); }
        };
        window.Activated += (_,__) => { if(!busy && !finished) Refresh(); };
        window.Closing += (_,e) => e.Cancel=busy;
        Refresh();
    }

    void Navigate(bool next)
    {
        var choice=choices[Scope];
        var desktop=UI<CheckBox>(Portable ? "PortableDesktop" : "Desktop");
        if (page==Page.Location)
        {
            choice.Path=Box("AppPath").Text;
            choice.Data=Box("DataPath").Text;
            choice.Desktop=desktop.IsChecked==true;
        }
        if (next) page++; else page--;
        Label("Notice").Visibility=Visibility.Collapsed;
        if (page==Page.Location)
        {
            Box("AppPath").Text=choice.Path;
            Box("DataPath").Text=choice.Data ?? "";
            desktop.IsChecked=choice.Desktop;
        }
        Refresh();
    }

    void Refresh()
    {
        ApplyPalette(window);
        FindPage("Welcome",Page.Welcome);
        FindPage("Modes",Page.Layout);
        FindPage("Scopes",Page.Scope);
        FindPage("Options",Page.Location);
        Label("Heading").Visibility=Label("Intro").Visibility=Btn("Back").Visibility=
            page==Page.Welcome ? Visibility.Collapsed : Visibility.Visible;
        Btn("Go").Content=Text("下一步","Next");
        if (page==Page.Welcome)
        {
            Btn("Go").Content=Text("开始设置","Get started");
            return;
        }
        if (page==Page.Layout)
        {
            Label("Heading").Text=Text("选择界面模式","Choose a layout");
            Label("Intro").Text=Text("选择首次打开时的布局，之后可在设置中随时更改。","Choose how DisplayDeck opens. You can change this later in Settings.");
            return;
        }
        if (page==Page.Scope)
        {
            Label("Heading").Text=Text("选择安装方式","Choose an installation type");
            Label("Intro").Text=Text("选择谁可以使用 DisplayDeck，或直接解压便携版。","Choose who can use DisplayDeck or extract a portable copy.");
            return;
        }
        bool portable=Portable, ready=portable || Deployment.HasRuntime();
        Label("Heading").Text=Text("选择安装位置","Choose a location");
        Label("Intro").Text=portable ? Text("解压到空文件夹。移动时请一并带走 data 目录。","Extract to an empty folder. Keep the data folder with the app when moving it.") :
            Scope==0 ? Text("仅为当前用户安装。请选择此账户可写入的目录。","Just for you. Choose a folder you can write to.") :
            Text("为所有用户安装。默认按 Windows 账户分别保存数据。","Install for all users. Each Windows account has its own data by default.");
        Label("AppLabel").Text = portable ? Text("解压位置","Extract to") : Text("程序安装位置","Application folder");
        UI<StackPanel>("DataGroup").Visibility = portable ? Visibility.Collapsed : Visibility.Visible;
        UI<CheckBox>("PortableDesktop").Visibility = portable ? Visibility.Visible : Visibility.Collapsed;
        Btn("RuntimeLink").Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        Label("Runtime").Text = portable ? Text("已内置 .NET 10，可离线使用。删除便携版文件夹即可移除。",
            "Includes .NET 10 for offline use. Remove the portable folder to uninstall.") :
            ready ? Text("已检测到 .NET 10 Desktop Runtime（x64）。","Detected .NET 10 Desktop Runtime (x64).") :
            Text("请下载并运行微软 .NET 10 Desktop Runtime（x64）安装包，可能需要管理员权限。安装完成后返回此处。",
            "Download and install Microsoft .NET 10 Desktop Runtime (x64), then return here. Administrator approval may be required.");
        Btn("Go").Content = portable ? Text("解压便携版","Extract") : ready ?
            Text("开始安装","Install") : Text("重新检测","Check again");
    }

    void FindPage(string name,Page target) =>
        UI<FrameworkElement>(name).Visibility=page==target ? Visibility.Visible : Visibility.Collapsed;

    void Browse(string field)
    {
        using(var picker = new Forms.FolderBrowserDialog {SelectedPath=Box(field).Text,Description=Label(field=="AppPath"?"AppLabel":"DataLabel").Text})
            if(picker.ShowDialog()==Forms.DialogResult.OK) Box(field).Text=picker.SelectedPath;
    }

    void Notice(string message)
    {
        Label("Notice").Text=message;
        Label("Notice").Visibility=Visibility.Visible;
    }

    async void Run()
    {
        if (finished) { window.Close(); return; }
        if (busy) return;
        if (page!=Page.Location) { Navigate(true); return; }
        if (!Portable && !Deployment.HasRuntime()) { Refresh(); Notice(Text("尚未检测到运行时。","Runtime not detected yet.")); return; }
        busy=true;
        UI<StackPanel>("Options").IsEnabled=Btn("Back").IsEnabled=Btn("Go").IsEnabled=Btn("Cancel").IsEnabled=false;
        UI<ProgressBar>("Progress").Visibility=Visibility.Visible;
        Label("Notice").Visibility=Visibility.Collapsed;
        try
        {
            string root=Deployment.Validate(Box("AppPath").Text);
            if (Portable)
            {
                bool shortcut = UI<CheckBox>("PortableDesktop").IsChecked == true;
                await Task.Run(()=>Deployment.Install(root,"",false,true,false));
                try { PortableShortcut(root,shortcut,Folder(Environment.SpecialFolder.DesktopDirectory)); }
                catch (Exception error)
                {
                    Notice(Text("便携版已解压，但无法创建快捷方式。","Extracted, but the shortcut could not be created. ") + error.Message);
                }
            }
            else
            {
                var data=Deployment.Validate(Box("DataPath").Text);
                if (Same(data,root) || data.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Text("请将用户数据保存在安装目录以外。","Keep user data outside the installation folder."));
                if (Same(data,defaultData)) data="";
                else
                {
                    Directory.CreateDirectory(data);
                    using(File.Create(Path.Combine(data,Guid.NewGuid()+".tmp"),4096,FileOptions.DeleteOnClose)) { }
                }
                bool desktop = UI<CheckBox>("Desktop").IsChecked==true;
                if (Scope==0)
                {
                    using (var mutex = new Mutex(true,@"Local\DisplayDeck.Setup.User",out var owned))
                    {
                        if (!owned) throw new IOException(Text("已有安装正在运行。","Another installation is in progress."));
                        Deployment.Install(root,data,desktop,false,false);
                    }
                }
                else
                {
                    var args = "--install \""+root+"\" \""+data+"\" "+(desktop?"1":"0");
                    using(var child=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args)
                        {UseShellExecute=true,Verb="runas"}))
                    {
                        await Task.Run(()=>child.WaitForExit());
                        if(child.ExitCode!=0) return;
                    }
                }
            }
            try
            {
                string directory = Portable ? Path.Combine(root,"data") : Deployment.Validate(Box("DataPath").Text);
                SaveInitialMode(directory);
            }
            catch (Exception error)
            {
                Notice(Text("未能保存界面模式，请在设置中更改。","Could not save layout. Change it in Settings. ") + error.Message);
            }
            ShowCompletion(root);
        }
        catch(Exception e) { Notice(e.Message); }
        finally
        {
            busy=false;
            UI<ProgressBar>("Progress").Visibility=Visibility.Collapsed;
            UI<StackPanel>("Options").IsEnabled=Btn("Back").IsEnabled=Btn("Go").IsEnabled=Btn("Cancel").IsEnabled=true;
        }
    }

    void SaveInitialMode(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory,"DisplayDeck.initial-mode");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp,UI<RadioButton>("Minimal").IsChecked == true ? "minimal" : "regular");
            if (File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        }
        finally { File.Delete(temp); }
    }

    void ShowCompletion(string root)
    {
        finished=true;
        UI<StackPanel>("Welcome").Visibility=UI<Grid>("Scopes").Visibility=Visibility.Collapsed;
        Label("Heading").Visibility=Label("Intro").Visibility=Visibility.Visible;
        UI<Grid>("Modes").Visibility=Btn("Back").Visibility=Visibility.Collapsed;
        UI<StackPanel>("Options").Visibility=Btn("Cancel").Visibility=Visibility.Collapsed;
        Label("Heading").Text=Portable ? Text("便携版已就绪","Portable edition ready") : Text("安装完成","Installation complete");
        string exe = Path.Combine(root,"DisplayDeck.exe");
        Label("Intro").Text=exe;
        Btn("Go").Content=Text("完成","Finish");
        if (Portable) return;

        Btn("Go").SetResourceReference(Control.BackgroundProperty, "Soft");
        Btn("Go").SetResourceReference(Control.ForegroundProperty, "Brand");
        var launch = Btn("Launch");
        launch.Content = Text("打开 DisplayDeck","Open DisplayDeck");
        launch.Visibility = Visibility.Visible;
        launch.Click += (_,__) =>
        {
            try
            {
                // Launch from the original wizard, never from the elevated install worker.
                using (Process.Start(new ProcessStartInfo(exe)
                    { WorkingDirectory = root, UseShellExecute = false })) { }
                window.Close();
            }
            catch (Exception ex)
            {
                Notice(Text("无法打开 DisplayDeck。","Could not open DisplayDeck. ") + ex.Message);
            }
        };
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if(args.Length==4 && args[0]=="--install")
            {
                using(var mutex = new Mutex(true,@"Global\DisplayDeck.Setup",out var owned))
                {
                    if(!owned) throw new IOException(Text("已有安装正在运行。","Another installation is in progress."));
                    Deployment.Install(args[1],args[2],args[3]=="1",false,true);
                }
                return 0;
            }
            var app=new Application();
            var wizard=new Wizard();
            if (args.Length == 1 && args[0] == "--verify")
            {
                wizard.window.ShowInTaskbar = false;
                wizard.window.ShowActivated = false;
                wizard.window.Opacity = 0;
                wizard.window.ContentRendered += (_,__) =>
                    app.Shutdown(wizard.Btn("Go").ActualWidth > 0 ? 0 : 1);
            }
            return app.Run(wizard.window);
        }
        catch(Exception ex)
        {
            if (args.Length == 1 && args[0] == "--verify") return 1;
            MessageBox.Show(ex.Message,"DisplayDeck",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
}
