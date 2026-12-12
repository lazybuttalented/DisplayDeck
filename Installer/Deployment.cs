using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;
using static Package;

internal static class Deployment
{
    internal static bool HasRuntime()
    {
        const string key = @"SOFTWARE\dotnet\Setup\InstalledVersions\x64";
        using (var h = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
        using (var install = h.OpenSubKey(key))
        {
            var root = install?.GetValue("InstallLocation") as string ?? Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles),"dotnet");
            return Present(root,"Microsoft.WindowsDesktop.App","PresentationFramework.dll")
                && Present(root,"Microsoft.NETCore.App","coreclr.dll");
        }
    }

    static bool Present(string root,string name,string file)
    {
        var dir = Path.Combine(root,"shared",name);
        return Directory.Exists(dir) && Directory.EnumerateDirectories(dir,"10.0.*").Any(d =>
            System.Version.TryParse(Path.GetFileName(d),out var v) && v.Major == 10 && v.Minor == 0 &&
            File.Exists(Path.Combine(d,file)));
    }

    internal static string Validate(string path)
    {
        path = path.Trim();
        if (path.Length < 4 || !char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.Substring(2).Contains(":") || path.Contains("/") || path.Contains("\""))
            throw new IOException(Text("请选择本地磁盘上的完整目录。","Choose an absolute local folder."));
        path = Path.GetFullPath(path).TrimEnd('\\');
        if (path.Length < 4 || path.Length > 205 || path.Split('\\').Any(x => x.EndsWith(".") || x.EndsWith(" ")))
            throw new IOException(Text("目录无效或过长。","Invalid or overly long folder."));
        for (var d = new DirectoryInfo(path); d != null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Text("请直接选择目标目录，避免使用目录链接。","Select a folder without junctions or symbolic links."));
        return path;
    }

    internal static void Extract(string dir,string name,string resource)
    {
        using(var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidDataException(resource))
        using(var output = new FileStream(Path.Combine(dir,name), FileMode.CreateNew, FileAccess.Write))
            input.CopyTo(output);
    }

    internal static void Stage(string dir,string data,bool portable)
    {
        if (portable)
        {
            Extract(dir,"DisplayDeck.exe","Portable.exe");
            return;
        }
        foreach (var file in Files.Where(f => f != "DisplayDeck.data-path")) Extract(dir,file,file);
        using(var writer = new StreamWriter(new FileStream(Path.Combine(dir,"DisplayDeck.data-path"),FileMode.CreateNew)))
            writer.Write(data);
    }

    internal static void Install(string root,string data,bool desktop,bool portable,bool machine)
    {
        root = Validate(root);
        if (!portable)
        {
            if (machine && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException();
            if (!HasRuntime()) throw new InvalidOperationException(".NET 10 Desktop Runtime x64");
            if (data.Length > 0) data = Validate(data);
            if (InstalledFor(machine) != null && !Same(root,InstalledFor(machine)))
                throw new IOException(Text("更改安装位置前，请先卸载旧版。","Uninstall the previous version before changing folders."));
        }
        bool upgrade = !portable && Same(root,InstalledFor(machine));
        Directory.CreateDirectory(root);
        // A previous uninstall may still have its own image queued for reboot cleanup.
        bool PendingRemoval(string path)
        {
            string name = Path.GetFileName(path);
            return !portable && File.Exists(path) && name.StartsWith("Remove-") &&
                name.EndsWith(".tmp") && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name).Substring(7),"N",out _);
        }
        if (!upgrade && Directory.EnumerateFileSystemEntries(root).Any(p => !PendingRemoval(p)))
            throw new IOException(Text("请为 DisplayDeck 选择空文件夹。","Choose an empty DisplayDeck folder."));
        CommitFiles(root,data,portable,upgrade,() =>
        {
            try { Register(root,desktop,machine); }
            catch
            {
                if (!upgrade)
                {
                    Shortcut(root,true,false,machine);
                    Shortcut(root,false,false,machine);
                    Hive(machine).DeleteSubKey(UninstallKey(machine),false);
                }
                throw;
            }
        });
    }

    static void Register(string root,bool desktop,bool machine)
    {
        Shortcut(root,false,true,machine);
        Shortcut(root,true,desktop,machine);
        using(var key = Hive(machine).CreateSubKey(UninstallKey(machine)))
        {
            key.SetValue("DisplayName",machine ? "DisplayDeck" : Text("DisplayDeck（当前用户）","DisplayDeck (current user)"));
            key.SetValue("Publisher","DisplayDeck Contributors");
            key.SetValue("InstallLocation",root);
            key.SetValue("DisplayIcon",Path.Combine(root,"DisplayDeck.exe"));
            key.SetValue("UninstallString","\""+Path.Combine(root,"Uninstall.exe")+"\"");
            key.SetValue("NoModify",1);
            key.SetValue("NoRepair",1);
            key.SetValue("DisplayVersion",Package.Version);
        }
    }

    internal static void CommitFiles(string root,string data,bool portable,bool upgrade,Action register)
    {
        var stage = Path.Combine(root,".setup-"+Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(stage,"previous");
        Directory.CreateDirectory(backup);
        var moved = new List<string>();
        var saved = new List<string>();
        bool done = false;
        try
        {
            Stage(stage,data,portable);
            if (upgrade)
            {
                foreach (var file in Files)
                {
                    var path = Path.Combine(root,file);
                    if (File.Exists(path))
                        using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                }
            }
            foreach (var file in portable ? new[]{"DisplayDeck.exe"} : Files)
            {
                var dest = Path.Combine(root,file);
                if (upgrade && File.Exists(dest))
                {
                    File.Move(dest,Path.Combine(backup,file));
                    saved.Add(file);
                }
                File.Move(Path.Combine(stage,file),dest);
                moved.Add(file);
            }
            if (!portable) register();
            done = true;
        }
        catch
        {
            foreach(var f in moved) File.Delete(Path.Combine(root,f));
            foreach(var f in saved) File.Move(Path.Combine(backup,f),Path.Combine(root,f));
            throw;
        }
        finally
        {
            try
            {
                foreach(var f in Files)
                {
                    File.Delete(Path.Combine(stage,f));
                    if(done) File.Delete(Path.Combine(backup,f));
                }
                Directory.Delete(backup);
                Directory.Delete(stage);
            }
            catch(IOException) { } // Leave recoverable backups on a failed rollback.
            catch(UnauthorizedAccessException) { }
        }
    }
}
