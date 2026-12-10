using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OverlayApp.Services
{
    internal static class GameProfiles
    {
        internal static bool SameExecutable(GameProfile profile, WindowInfo window) =>
            profile.ExecutablePath.Length > 0
                ? StringComparer.OrdinalIgnoreCase.Equals(profile.ExecutablePath, window.ExecutablePath)
                : StringComparer.OrdinalIgnoreCase.Equals(profile.ProcessName, window.ProcessName);

        internal static GameProfile? Resolve(IReadOnlyList<GameProfile> profiles, IReadOnlyList<WindowInfo> windows,
            WindowInfo window, bool selected)
        {
            var candidates = profiles.Where(profile => SameExecutable(profile, window)).ToArray();
            var exact = candidates.Where(profile => profile.Title == window.Title).ToArray();
            if (exact.Length == 1 && (selected || windows.Count(item =>
                    SameExecutable(exact[0], item) && item.Title == window.Title) == 1))
                return exact[0];
            if (exact.Length == 0 && candidates.Length == 1 && windows.Count(item =>
                    SameExecutable(candidates[0], item)) == 1)
                return candidates[0];
            return null;
        }
    }
}
