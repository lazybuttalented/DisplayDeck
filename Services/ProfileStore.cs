using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

    /// <summary>
    /// Data directory resolution:
    /// 1. Portable mode: "data" next to the executable, if that location is writable (default for ZIP releases).
    /// 2. Fallback: %APPDATA%\DisplayDeck (e.g. when installed under Program Files or a read-only folder).
    /// </summary>
    public static string DataDir => _dataDir.Value;

    private static string ResolveDataDir()
    {
        string portableDir = Path.Combine(AppContext.BaseDirectory, "data");
        if (IsDirectoryWritable(portableDir))
            return portableDir;

        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayDeck");
        try { Directory.CreateDirectory(appDataDir); } catch { /* surfaced later by actual I/O */ }
        return appDataDir;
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
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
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
            string backup = Path.Combine(dir, $"{name}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}{ext}");
            File.Move(path, backup, overwrite: true);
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
        Directory.CreateDirectory(DataDir);
        if (File.Exists(ProfilesPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<List<DisplayProfile>>(File.ReadAllText(ProfilesPath), JsonOpts);
                if (loaded != null)
                {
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
            }
            catch (Exception ex)
            {
                string? backup = BackupCorruptFile(ProfilesPath);
                Log($"Failed to load profiles.json: {ex.Message}" +
                    (backup != null ? $" — original preserved as {Path.GetFileName(backup)}" : ""));
            }
        }
        return new List<DisplayProfile>();
    }

    public static void SaveCustomProfiles(List<DisplayProfile> customProfiles)
    {
        Directory.CreateDirectory(DataDir);
        var clean = customProfiles.Where(p => string.IsNullOrEmpty(p.SystemAction)).ToList();
        WriteAllTextAtomic(ProfilesPath, JsonSerializer.Serialize(clean, JsonOpts));
    }

    public static void ExportToFile(List<DisplayProfile> customProfiles, string filePath)
    {
        var clean = customProfiles.Where(p => string.IsNullOrEmpty(p.SystemAction)).ToList();
        WriteAllTextAtomic(filePath, JsonSerializer.Serialize(clean, JsonOpts));
    }

    public static List<DisplayProfile> ImportFromFile(string filePath)
    {
        var loaded = JsonSerializer.Deserialize<List<DisplayProfile>>(File.ReadAllText(filePath), JsonOpts);
        if (loaded == null) return new List<DisplayProfile>();
        return loaded.Where(p => string.IsNullOrEmpty(p.SystemAction) && p.Paths.Count > 0).ToList();
    }
}
