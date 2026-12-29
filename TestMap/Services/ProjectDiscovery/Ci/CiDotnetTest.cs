using System.Text.RegularExpressions;
using TestMap.Models.Code;

namespace TestMap.Services.ProjectDiscovery.Ci;

/// <summary>
/// The arguments of one <c>dotnet test</c>. Only what is listed here is known. An argument that isn't makes the
/// command unreadable when it could change which tests run, and nothing is ever passed on as text.
/// </summary>
internal sealed partial record CiDotnetTest
{
    /// <summary>Why the command can't be used. Empty when it can.</summary>
    public string Problem { get; private init; } = string.Empty;

    /// <summary>A solution, a project, a folder, or empty.</summary>
    public string Target { get; private init; } = string.Empty;

    public string Framework { get; private init; } = string.Empty;
    public string Configuration { get; private init; } = string.Empty;
    public string Filter { get; private init; } = string.Empty;

    /// <summary>What <c>--collect</c> asks for. Unknown when it isn't there or is neither of the two that TestMap has.</summary>
    public CoverageCollectorType Collector { get; private init; }

    public IReadOnlyList<string> LeftOut { get; private init; } = [];

    /// <summary>TestMap sets these itself, or they change only what is printed or written.</summary>
    private static readonly HashSet<string> WithValue =
    [
        "logger", "l", "results-directory", "verbosity", "v", "diag", "d", "output", "o",
        "artifacts-path", "blame-hang-timeout", "blame-hang-dump-type", "blame-crash-dump-type", "tl",
        "report-trx-filename", "coverage-output", "coverage-output-format"
    ];

    private static readonly HashSet<string> Flags =
    [
        "no-build", "no-restore", "nologo", "no-logo", "blame", "blame-crash", "blame-crash-collect-always",
        "blame-hang", "interactive", "disable-build-servers", "no-progress", "report-trx", "coverage", "force",
        "no-ansi", "bl", "m", "nr", "graph", "tl"
    ];

    /// <summary>These can change what the tests do, so the record says that they weren't used.</summary>
    private static readonly HashSet<string> Named =
        ["settings", "s", "runtime", "arch", "a", "os", "environment", "e", "test-adapter-path", "r"];

    /// <param name="words">What follows <c>dotnet test</c>.</param>
    public static CiDotnetTest Read(IReadOnlyList<string> words)
    {
        var targets = new List<string>();
        var leftOut = new List<string>();
        string framework = string.Empty, configuration = string.Empty, filter = string.Empty;
        var collector = CoverageCollectorType.Unknown;

        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word == "--")
            {
                var rest = words.Skip(i + 1).ToList();
                if (rest.Any(x => !x.IsKnown() || FilterWord().IsMatch(x)))
                    return Unusable("it may choose tests after `--`, which TestMap doesn't read");
                if (rest.Count > 0) leftOut.Add("the arguments after `--`");
                break;
            }

            if (!Option().IsMatch(word))
            {
                targets.Add(word);
                continue;
            }

            var match = Option().Match(word);
            var name = match.Groups["name"].Value;
            var isLong = match.Groups["dash"].Value == "--";
            if (isLong) name = name.ToLowerInvariant();
            var value = match.Groups["value"].Success ? match.Groups["value"].Value : null;
            string Next() => value ?? (i + 1 < words.Count ? words[++i] : CiText.Unknown.ToString());

            switch (name)
            {
                case "f" or "framework":
                    framework = Next();
                    break;
                case "c" or "configuration":
                    configuration = Next();
                    break;
                case "filter":
                    filter = Next();
                    if (!filter.IsKnown()) return Unusable("TestMap can't read the value of its filter");
                    break;
                case "collect":
                    collector = CollectorOf(Next()) is var asked && asked != CoverageCollectorType.Unknown ? asked : collector;
                    break;
                case "p" or "property" or "P":
                    foreach (var property in Next().Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var at = property.IndexOf('=');
                        var key = at < 0 ? property : property[..at];
                        if (key.Equals("Configuration", StringComparison.OrdinalIgnoreCase)) configuration = property[(at + 1)..];
                        else if (key.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase)) framework = property[(at + 1)..];
                        else if (!key.IsKnown()) leftOut.Add("a property that can't be read");
                        else if (!CoverageProperty().IsMatch(key)) leftOut.Add($"the property `{Shown(key)}`");
                    }

                    break;
                case "project" or "solution":
                    targets.Add(Next());
                    break;
                case "t" or "list-tests":
                    return Unusable("it only lists the tests");
                default:
                    if (Named.Contains(name))
                    {
                        Next();
                        leftOut.Add($"`{match.Groups["dash"].Value}{name}`");
                    }
                    else if (WithValue.Contains(name) && (value != null || name != "tl"))
                    {
                        Next();
                    }
                    else if (!Flags.Contains(name))
                    {
                        return Unusable(name.Contains("filter")
                            ? $"TestMap can't read its filter `{Shown(word)}`"
                            : $"TestMap doesn't know its option `{Shown(word)}`");
                    }

                    break;
            }
        }

        if (targets.Count > 1) return Unusable("it names more than one target");
        if (targets.Count == 1 && !targets[0].IsKnown())
            return Unusable("what it tests comes from a value that TestMap can't read");
        if (filter.Length > 0 && !OnlyLeavesOut(filter))
            return Unusable($"its filter `{Shown(filter)}` picks tests, so it may leave most of them out");

        if (framework.Length > 0 && !PlainValue().IsMatch(framework))
        {
            leftOut.Add("the framework, which can't be read");
            framework = string.Empty;
        }

        if (configuration.Length > 0 && !PlainValue().IsMatch(configuration))
        {
            leftOut.Add("the configuration, which can't be read");
            configuration = string.Empty;
        }

        return new CiDotnetTest
        {
            Target = targets.FirstOrDefault() ?? string.Empty,
            Framework = framework,
            Configuration = configuration,
            Filter = filter,
            Collector = collector,
            LeftOut = leftOut.Distinct().ToList()
        };
    }

    public static CiDotnetTest Unusable(string problem)
    {
        return new CiDotnetTest { Problem = problem };
    }

    /// <summary>A collector can have settings behind a semicolon, such as <c>Code Coverage;Format=Cobertura</c>.</summary>
    private static CoverageCollectorType CollectorOf(string value)
    {
        return value.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "xplat code coverage" => CoverageCollectorType.Coverlet,
            "code coverage" => CoverageCollectorType.MicrosoftCodeCoverage,
            _ => CoverageCollectorType.Unknown
        };
    }

    /// <summary>
    /// Whether every part of a filter takes something away, such as <c>Category!=Slow&amp;Name!~Live</c>. The
    /// characters are limited too, because the filter is passed on.
    /// </summary>
    private static bool OnlyLeavesOut(string filter)
    {
        return filter.Length <= 500 &&
               filter.Split('&').All(part => LeavesOut().IsMatch(part.Trim()));
    }

    /// <summary>A short, harmless form for a reason.</summary>
    private static string Shown(string text)
    {
        var plain = new string(text.Select(c => c == CiText.Unknown ? '…' : char.IsControl(c) || c == '`' ? ' ' : c).ToArray());
        return plain.Length > 80 ? plain[..80] + "…" : plain;
    }

    // "/p:Name=Value" is the same as "-p:Name=Value". A path like "/src/A.csproj" is no option.
    [GeneratedRegex(@"^(?<dash>--|-|/(?=[A-Za-z]+:))(?<name>[A-Za-z][A-Za-z-]*)([:=](?<value>.*))?$", RegexOptions.Singleline)]
    private static partial Regex Option();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9._-]{0,49}$")]
    private static partial Regex PlainValue();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.]*!(=|~)[A-Za-z0-9_][A-Za-z0-9_. -]*$")]
    private static partial Regex LeavesOut();

    [GeneratedRegex("filter|where|namespace|class|trait|method", RegexOptions.IgnoreCase)]
    private static partial Regex FilterWord();

    [GeneratedRegex("^(CollectCoverage|Coverlet.*|MergeWith|Threshold.*|Exclude|ExcludeByFile|ExcludeByAttribute|Include|IncludeTestAssembly|SkipAutoProps|DeterministicReport|UseSourceLink)$", RegexOptions.IgnoreCase)]
    private static partial Regex CoverageProperty();
}
