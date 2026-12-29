using System.Text.RegularExpressions;

namespace TestMap.Rules;

/// <summary>Puts target frameworks in order, the newest first.</summary>
internal static class TargetFrameworks
{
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
            .ThenByDescending(x => x.Name.StartsWith("net", StringComparison.OrdinalIgnoreCase))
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
            ? Create(name, standardOrCore)
            : new Framework(name, false, false, -1, -1);
    }

    private static Framework Create(string name, Match match, bool isModernNet = false, bool isNetFramework = false)
    {
        return new Framework(
            name,
            isModernNet,
            isNetFramework,
            int.TryParse(match.Groups["major"].Value, out var major) ? major : -1,
            int.TryParse(match.Groups["minor"].Value, out var minor) ? minor : 0);
    }

    private sealed record Framework(string Name, bool IsModernNet, bool IsNetFramework, int Major, int Minor);
}
