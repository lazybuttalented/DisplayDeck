using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DisplayDeck.Models;

namespace DisplayDeck.Services;

internal static class ProfileCommand
{
    internal static bool IsCommand(string flag) =>
        flag.Equals("--mode", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--apply", StringComparison.OrdinalIgnoreCase);

    internal static string Apply(string flag, string argument, IEnumerable<DisplayProfile> profiles)
    {
        using var lease = new DisplayLease();
        var key = argument.ToLowerInvariant();
        if (flag.Equals("--mode", StringComparison.OrdinalIgnoreCase) && key is "extend" or "primary" or "clone")
            return DisplayEngine.ApplySystemPreset(key);

        var profile = profiles.Concat(ProfileStore.GetUniversalPresets()).FirstOrDefault(p =>
            string.Equals(p.Id, argument, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, argument, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Profile not found: {argument}");
        string result;
        var issues = new List<string>();
        try { result = DisplayEngine.ApplyProfile(profile); }
        catch (DisplayEngine.PartialDisplayException ex) { issues.Add(ex.Message); result = "Partial"; }
        if (profile.IncludeBrightnessAndColor && profile.Paths.Count > 0)
        {
            Thread.Sleep(550);
            issues.AddRange(MonitorControlService.ApplySavedBrightnessAndColor(profile.Paths).Issues);
        }
        if (issues.Count > 0) throw new InvalidOperationException("Partially applied: " + string.Join("; ", issues));
        return $"{profile.Name}: {result}";
    }
}
