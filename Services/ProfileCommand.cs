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
        var key = argument.ToLowerInvariant();
        if (flag.Equals("--mode", StringComparison.OrdinalIgnoreCase) && key is "extend" or "primary" or "clone")
            return DisplayEngine.ApplySystemPreset(key);

        var profile = profiles.Concat(ProfileStore.GetUniversalPresets()).FirstOrDefault(p =>
            string.Equals(p.Id, argument, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, argument, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Profile not found: {argument}");
        var result = DisplayEngine.ApplyProfile(profile);
        if (profile.IncludeBrightnessAndColor && profile.Paths.Count > 0)
        {
            Thread.Sleep(550);
            MonitorControlService.ApplySavedBrightnessAndColor(profile.Paths);
        }
        return $"{profile.Name}: {result}";
    }
}
