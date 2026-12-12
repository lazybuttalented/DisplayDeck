using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Win32;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Package
{
    internal const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DisplayDeck";
    internal static readonly string[] Files = { "DisplayDeck.exe", "DisplayDeck.dll",
        "DisplayDeck.deps.json", "DisplayDeck.runtimeconfig.json", "DisplayDeck.data-path",
        "LICENSE.txt", "Uninstall.exe" };
    internal static string Version => Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;
    internal static string Text(string zh, string en) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;
    internal static string Folder(Environment.SpecialFolder id) => Environment.GetFolderPath(id);
    internal static RegistryKey Hive(bool machine) => machine ? Registry.LocalMachine : Registry.CurrentUser;
    internal static string UninstallKey(bool machine) => machine ? Key : Key + ".User";
    internal static string InstalledFor(bool machine)
    {
        using (var entry = Hive(machine).OpenSubKey(UninstallKey(machine)))
            return entry?.GetValue("InstallLocation") as string;
    }

    internal static bool Same(string a, string b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    internal static Window LoadWindow()
    {
        Window window;
        using(var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Wizard.xaml"))
            window = (Window)XamlReader.Load(xaml);
        using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("Icon.ico"))
            window.Icon = BitmapDecoder.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderByDescending(f => f.PixelWidth).First();
        ((Image)window.FindName("Logo")).Source = window.Icon;
        return window;
    }

    internal static void ApplyPalette(Window window)
    {
        bool dark = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",1) as int?) == 0;
        var names = new[]{"Canvas","Surface","Ink","Muted","Line","Brand","Soft"};
        var palette = dark ? new[]{"#15161C","#21232D","#F6F7FD","#B1B6CA","#343643","#A5AAFF","#303355"} :
            new[]{"#F4F4F6","#FFFFFF","#252525","#696F7A","#E5E7EB","#434AF9","#EEF0FF"};
        for(int i=0;i<names.Length;i++)
            window.Resources[names[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[i]));
    }

    internal static void RemovePayload(string root)
    {
        foreach (var file in Files)
            if (file != "Uninstall.exe") File.Delete(Path.Combine(root,file));
    }

    internal static string Link(bool desktop, bool machine)
    {
        var location = desktop
            ? (machine ? Environment.SpecialFolder.CommonDesktopDirectory : Environment.SpecialFolder.DesktopDirectory)
            : (machine ? Environment.SpecialFolder.CommonPrograms : Environment.SpecialFolder.Programs);
        return Path.Combine(Folder(location),"DisplayDeck.lnk");
    }

    internal static void Shortcut(string root, bool desktop, bool create, bool machine)
        => WriteShortcut(root, Link(desktop,machine), create);

    internal static void PortableShortcut(string root, bool create, string desktop)
    {
        if (!create) return;
        if (string.IsNullOrWhiteSpace(desktop)) throw new DirectoryNotFoundException("Desktop");
        string path = Path.Combine(desktop, "DisplayDeck Portable.lnk");
        for (int i = 2; File.Exists(path); i++)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            if (Same((string)shell.CreateShortcut(path).TargetPath, Path.Combine(root,"DisplayDeck.exe"))) return;
            path = Path.Combine(desktop, "DisplayDeck Portable (" + i + ").lnk");
        }
        WriteShortcut(root,path,true);
    }

    static void WriteShortcut(string root, string path, bool create)
    {
        string target = Path.Combine(root, "DisplayDeck.exe");
        if (!create && !File.Exists(path)) return;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(path);
        if (File.Exists(path) && !Same((string)link.TargetPath, target)) return;
        if (!create) { File.Delete(path); return; }
        link.TargetPath = target;
        link.Arguments = "";
        link.WorkingDirectory = root;
        link.IconLocation = target + ",0";
        link.Save();
    }
}
