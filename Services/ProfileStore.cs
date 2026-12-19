using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using DisplayDeck.Models;

namespace DisplayDeck.Services;

public static class ProfileStore
{
    public const string SysExtendId = "sys-extend";
    public const string SysPrimaryId = "sys-primary";
    public const string SysCloneId = "sys-clone";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Lazy<string> _dataDir = new(ResolveDataDir);

    public static string DataDir => _dataDir.Value;

    private static string ResolveDataDir()
    {
        var root = AppContext.BaseDirectory;
        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayDeck");
        var marker = Path.Combine(root, "DisplayDeck.data-path");
        if (File.Exists(marker))
        {
            string configured = File.ReadAllText(marker).Trim();
            if (configured.Length > 0 && !Path.IsPathFullyQualified(configured))
                throw new InvalidDataException("Invalid DisplayDeck data directory.");
            return configured.Length == 0 ? roaming : configured;
        }
        var portable = Path.Combine(root, "data");
        return IsDirectoryWritable(portable) ? portable : roaming;
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".write-test-{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Atomically writes text: writes to a temp file in the same directory, then replaces the target.
    /// Prevents truncated/corrupt JSON if the process crashes or power is lost mid-write.
    /// </summary>
    public static void WriteAllTextAtomic(string path, string contents)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, contents);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
            using var mutex = new Mutex(false, @"Local\DisplayDeck.Write." + key);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(3)))
                    throw new IOException($"Write timeout: {path}");
            }
            catch (AbandonedMutexException) { /* Previous writer exited. We now own the lock. */ }
            try { File.Move(tmp, path, overwrite: true); }
            finally { mutex.ReleaseMutex(); }
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Renames an unreadable/corrupt file aside (e.g. profiles.corrupt-20261211-141500.json)
    /// so a subsequent save never silently overwrites the user's data.
    /// </summary>
    public static string? BackupCorruptFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string dir = Path.GetDirectoryName(path) ?? DataDir;
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            string backup = Path.Combine(dir, $"{name}.corrupt-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}{ext}");
            File.Move(path, backup);
            return backup;
        }
        catch
        {
            return null;
        }
    }
    public static string ProfilesPath => Path.Combine(DataDir, "profiles.json");
    public static string LogPath => Path.Combine(DataDir, "displaydeck.log");
    private static readonly object LogLock = new();
    private const long MaxLogBytes = 1024 * 1024; // 1 MB rotation threshold

    public static void Log(string message)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= MaxLogBytes)
                {
                    string oldLog = Path.Combine(DataDir, "displaydeck.old.log");
                    if (File.Exists(oldLog)) File.Delete(oldLog);
                    File.Move(LogPath, oldLog);
                }
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }
    }

    /// <summary>
    /// Universal Windows presets that work out-of-the-box on ANY machine without hardcoded monitors.
    /// </summary>
    public static List<DisplayProfile> GetUniversalPresets()
    {
        return new List<DisplayProfile>
        {
            new()
            {
                Id = SysExtendId,
                Name = L10n.T("preset.extend.name"),
                Subtitle = L10n.T("preset.extend.sub"),
                Category = "preset",
                SystemAction = "extend",
                AccentTag = "indigo",
                CreatedAt = "System",
                UpdatedAt = "System"
            },
            new()
            {
                Id = SysPrimaryId,
                Name = L10n.T("preset.primary.name"),
                Subtitle = L10n.T("preset.primary.sub"),
                Category = "preset",
                SystemAction = "primary",
                AccentTag = "purple",
                CreatedAt = "System",
                UpdatedAt = "System"
            },
            new()
            {
                Id = SysCloneId,
                Name = L10n.T("preset.clone.name"),
                Subtitle = L10n.T("preset.clone.sub"),
                Category = "preset",
                SystemAction = "clone",
                AccentTag = "blue",
                CreatedAt = "System",
                UpdatedAt = "System"
            }
        };
    }

    public static List<DisplayProfile> LoadCustomProfiles()
    {
        if (File.Exists(ProfilesPath))
        {
            try
            {
                var loaded = ReadProfiles(ProfilesPath);
                // Migrate any legacy machine-specific "preset" entries cleanly to "custom" ("My Profiles")
                bool changed = false;
                foreach (var p in loaded)
                {
                    if (string.IsNullOrEmpty(p.SystemAction) && p.Category == "preset")
                    {
                        p.Category = "custom";
                        p.IsPinned = true;
                        changed = true;
                    }
                }
                // Strip out system presets if older format stored them
                var customOnly = loaded.Where(p => string.IsNullOrEmpty(p.SystemAction)).ToList();
                if (changed || customOnly.Count != loaded.Count) SaveCustomProfiles(customOnly);
                return customOnly;
            }
            catch (JsonException ex)
            {
                string? backup = BackupCorruptFile(ProfilesPath);
                if (backup == null) throw new IOException($"Cannot preserve {ProfilesPath}", ex);
                Log($"Failed to load profiles.json: {ex.Message}" +
                    (backup != null ? $" — original preserved as {Path.GetFileName(backup)}" : ""));
            }
        }
        return new List<DisplayProfile>();
    }

    internal static string ReadSnapshot(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static List<DisplayProfile> ReadProfiles(string file)
    {
        var profiles = JsonSerializer.Deserialize<List<DisplayProfile>>(ReadSnapshot(file), JsonOpts)
            ?? throw new JsonException("Missing profiles array.");
        foreach (var p in profiles)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || p.Name == null ||
                p.Paths == null || p.Paths.Any(item => item == null))
                throw new JsonException("Invalid profile or display path.");
        }
        return profiles;
    }

    public static void SaveCustomProfiles(List<DisplayProfile> customProfiles)
        => ExportToFile(customProfiles, ProfilesPath);

    public static void ExportToFile(List<DisplayProfile> customProfiles, string filePath)
    {
        var clean = customProfiles.Where(p => string.IsNullOrEmpty(p.SystemAction)).ToList();
        WriteAllTextAtomic(filePath, JsonSerializer.Serialize(clean, JsonOpts));
    }

    public static List<DisplayProfile> ImportFromFile(string filePath)
    {
        if (new FileInfo(filePath).Length > 32 * 1024 * 1024)
            throw new InvalidDataException(L10n.IsEnglish ? "Profile file exceeds 32 MB." : "配置文件超过 32 MB。");
        var loaded = ReadProfiles(filePath).Where(p => string.IsNullOrEmpty(p.SystemAction)).ToList();
        if (loaded.Count == 0 || loaded.Count > 4096 || loaded.Any(p =>
            string.IsNullOrWhiteSpace(p.Name) || p.Paths.Count is 0 or > 128 ||
            p.Paths.Any(x => x.SrcWidth == 0 || x.SrcHeight == 0 || x.Rotation > 4 ||
                x.SavedBrightness is < 0 or > 100 || x.SourceAdapterPath == null ||
                x.TargetAdapterPath == null || x.MonitorDevicePath == null || x.MonitorName == null)))
            throw new InvalidDataException(L10n.IsEnglish ? "Invalid display profiles." : "显示配置内容无效。");
        return loaded;
    }
}
