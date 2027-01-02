using System.Text.RegularExpressions;

namespace TestMap.Rules;

/// <summary>Puts target frameworks in order, the newest first.</summary>
internal static class TargetFrameworks
{
    private static readonly Version NoVersion = new(0, 0);

    /// <summary>
    /// Modern .NET (net5.0 and later) comes first, .NET Framework (net48) last, and everything else between
    /// them. Within each the higher version wins.
    /// </summary>
    public static string? Newest(IEnumerable<string> frameworks)
    {
        return frameworks
            .Select(Parse)
            .OrderByDescending(x => x.IsModernNet)
            .ThenBy(x => x.IsNetFramework)
            .ThenByDescending(x => x.Major)
            .ThenByDescending(x => x.Minor)
            .ThenByDescending(x => x.Patch)
            .ThenByDescending(x => x.Name.StartsWith("net", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    /// <summary>
    /// The one of a project's frameworks that is built when a project for <paramref name="framework"/> uses it: the same, or
    /// the newest that isn't newer. .NET comes before .NET Core, and that before .NET Standard. Null when none fits.
    /// </summary>
    public static string? Nearest(string framework, IEnumerable<string> listed)
    {
        var (own, ownPlatform, ownVersion) = SplitPlatform(framework);
        return listed
            .Select(name =>
            {
                var (parsed, platform, version) = SplitPlatform(name);
                return (Name: name, Framework: parsed, Platform: platform, Version: version);
            })
            .Where(x => x.Platform.Length == 0 ||
                        (x.Platform.Equals(ownPlatform, StringComparison.OrdinalIgnoreCase) && x.Version <= ownVersion))
            .Where(x => Fits(own, x.Framework))
            .OrderByDescending(x => x.Framework.IsModernNet)
            .ThenByDescending(x => x.Framework.IsNetFramework)
            .ThenBy(x => x.Framework.IsStandard)
            .ThenByDescending(x => x.Framework.Major)
            .ThenByDescending(x => x.Framework.Minor)
            .ThenByDescending(x => x.Framework.Patch)
            .ThenByDescending(x => x.Platform.Length > 0)
            .ThenByDescending(x => x.Version)
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    /// <summary>A place in the same order, higher for newer. The lowest for an empty name.</summary>
    public static (bool, bool, int, int) Rank(string framework)
    {
        if (framework.Length == 0) return (false, false, -2, 0);
        var parsed = Parse(framework);
        return (parsed.IsModernNet, !parsed.IsNetFramework, parsed.Major, parsed.Minor);
    }

    /// <summary>The .NET version of a framework, such as 8 for net8.0-android. Null for the others.</summary>
    public static int? DotNetMajor(string framework)
    {
        var match = Regex.Match(
            framework, @"^net(?:coreapp(?<major>[1-3])|(?<major>[5-9]|[1-9]\d))\.\d", RegexOptions.IgnoreCase);
        return match.Success ? int.Parse(match.Groups["major"].Value) : null;
    }

    private static bool Fits(Framework own, Framework used)
    {
        if (own.Major < 0 || used.Major < 0) return false;
        if (used.IsStandard && !own.IsStandard)
            // The last .NET Standard that each of them has.
            return IsUpTo(used, own.IsModernNet || (own is { IsNetFramework: false, Major: >= 3 }) ? (2, 1, 0) : (2, 0, 0));
        // Modern .NET continues .NET Core, and nothing else changes sides.
        return (own.IsNetFramework, own.IsStandard) == (used.IsNetFramework, used.IsStandard) &&
               IsUpTo(used, (own.Major, own.Minor, own.Patch));
    }

    private static bool IsUpTo(Framework framework, (int, int, int) newest)
    {
        return (framework.Major, framework.Minor, framework.Patch).CompareTo(newest) <= 0;
    }

    /// <summary><c>net8.0-windows10.0.19041</c> is .NET 8 for the platform <c>windows</c>, version 10.0.19041.</summary>
    private static (Framework Framework, string Platform, Version Version) SplitPlatform(string name)
    {
        var match = Regex.Match(
            name, @"^(?<framework>net\d+\.\d+)-(?<platform>[a-z]+)(?<version>\d+(\.\d+)*)?$", RegexOptions.IgnoreCase);
        if (!match.Success) return (Parse(name), string.Empty, NoVersion);

        var platform = match.Groups["platform"].Value;
        return (
            Parse(match.Groups["framework"].Value),
            platform,
            Version.TryParse(match.Groups["version"].Value, out var version)
                ? version
                // Without a version, Windows means Windows 7.
                : platform.Equals("windows", StringComparison.OrdinalIgnoreCase) ? new Version(7, 0) : NoVersion);
    }

    private static Framework Parse(string name)
    {
        var netFramework = Regex.Match(name, @"^net(?<major>[1-4])(?<minor>\d)(?<patch>\d)?$", RegexOptions.IgnoreCase);
        if (netFramework.Success) return Create(name, netFramework, isNetFramework: true);

        var modern = Regex.Match(name, @"^net(?<major>[5-9]|\d{2,})(?:\.(?<minor>\d+))?$", RegexOptions.IgnoreCase);
        if (modern.Success) return Create(name, modern, isModernNet: true);

        var standardOrCore = Regex.Match(
            name,
            @"^net(?:standard|coreapp)(?<major>\d+)(?:\.(?<minor>\d+))?$",
            RegexOptions.IgnoreCase);
        return standardOrCore.Success
            ? Create(
                name, standardOrCore, isStandard: name.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))
            : new Framework(name, false, false, false, -1, -1, 0);
    }

    private static Framework Create(
        string name, Match match, bool isModernNet = false, bool isNetFramework = false, bool isStandard = false)
    {
        return new Framework(
            name,
            isModernNet,
            isNetFramework,
            isStandard,
            int.TryParse(match.Groups["major"].Value, out var major) ? major : -1,
            int.TryParse(match.Groups["minor"].Value, out var minor) ? minor : 0,
            int.TryParse(match.Groups["patch"].Value, out var patch) ? patch : 0);
    }

    private sealed record Framework(
        string Name, bool IsModernNet, bool IsNetFramework, bool IsStandard, int Major, int Minor, int Patch);
}
