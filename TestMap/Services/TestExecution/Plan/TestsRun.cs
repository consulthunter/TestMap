using System.Security.Cryptography;
using System.Text.Json;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Plan;

/// <summary>Runs commands of a step, all or only the named ones, and gives what was written down about them.</summary>
public delegate Task<StepRecord> StepRunner(string step, IReadOnlyList<string> only);

/// <summary>The tests of a plan as they ran.</summary>
/// <param name="Second">The run with the other coverage tool, or null when every command left coverage.</param>
public sealed record TestsRun(PreparedPlan Prepared, StepRecord First, StepRecord? Second)
{
    /// <summary>For the document that goes into <c>coverage_reports</c>. Its layout is older than the plan.</summary>
    private const string SchemaVersion = "coverage-collection-v1";

    private const string CoverageEnding = ".cobertura.xml";
    private const string ResultEnding = ".trx";

    public bool HasCoverage => Records.Any(x => Coverage(x).Count > 0);

    private IEnumerable<CommandRecord> Records => First.Commands.Concat(Second?.Commands ?? []);

    /// <summary>The coverage files of every try, from the top of the repository.</summary>
    public IReadOnlyList<string> CoverageFiles()
    {
        return Records.SelectMany(Coverage).Distinct().ToList();
    }

    /// <summary>Runs the tests, and those that left no coverage once more with the other tool.</summary>
    public static async Task<TestsRun> RunAsync(PreparedPlan prepared, StepRunner run)
    {
        var first = await run(PlanSteps.Tests, []);
        // One that took all its time would take it again.
        var again = prepared.Tests
            .Where(x => first.Commands.Any(y => y.Name == x.Name && !y.TimedOut && Coverage(y).Count == 0))
            .Select(x => x.OtherName)
            .ToList();
        return new TestsRun(prepared, first, again.Count == 0 ? null : await run(PlanSteps.TestsOther, again));
    }

    /// <summary>
    /// The result files of tests that ran a second time and left results then too. Without them, each test counts once.
    /// </summary>
    public IReadOnlySet<string> RepeatedResults()
    {
        if (Second == null) return new HashSet<string>();
        return Prepared.Tests
            .Where(x => Second.Commands.Any(y => y.Name == x.OtherName && Results(y).Count > 0))
            .SelectMany(x => First.Commands.Where(y => y.Name == x.Name).SelectMany(Results))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// What was to be tested and left no result file in any try. <c>dotnet test</c> can run nothing and still end well, as
    /// with a target framework that a project doesn't have. A filter that leaves no test over gives a file.
    /// </summary>
    public IReadOnlyList<string> WithoutResults()
    {
        return Prepared.Tests
            .Where(x => Records.Where(y => y.Name == x.Name || y.Name == x.OtherName).All(y => Results(y).Count == 0))
            .Select(x => x.Path)
            .ToList();
    }

    /// <summary>
    /// How the coverage came about, for <see cref="Collection.CollectCoverageResultsService"/>. Every try is in it.
    /// </summary>
    /// <param name="merge">Null when there was nothing to merge.</param>
    /// <param name="directory">The checkout, which has the files by now.</param>
    public string DescribeCoverage(StepRecord? merge, string directory)
    {
        var tries = Prepared.Tests
            .SelectMany(x => new[] { (Test: x, Tool: x.Tool, Record: First.Commands.FirstOrDefault(y => y.Name == x.Name)),
                (Test: x, Tool: x.OtherTool, Record: Second?.Commands.FirstOrDefault(y => y.Name == x.OtherName)) })
            .Where(x => x.Record != null)
            .Select(x => (x.Test, x.Tool, Record: x.Record!))
            .ToList();
        var merged = merge?.Commands.FirstOrDefault();
        var isMerged = merged is { ExitCode: 0, Results.Count: > 0 };
        var inputs = merged?.Inputs ?? [];
        var status = !HasCoverage ? WithoutCoverage(tries.Select(x => x.Record).ToList()) : isMerged ? "Merged" : "MergeFailed";
        var last = Prepared.Tests.Select(x => tries.Last(y => y.Test == x).Record).ToList();
        var document = new
        {
            schemaVersion = SchemaVersion,
            runId = Prepared.RunId,
            status,
            reason = Reason(status, tries, directory),
            testReturnCode = last.FirstOrDefault(x => x.ExitCode != 0)?.ExitCode ?? 0,
            successfulCollector = string.Join(" + ", tries.Where(x => Coverage(x.Record).Count > 0)
                .Select(x => PlanRules.Collector(x.Tool)).Distinct()),
            providerAttempts = tries.Select((x, i) => new
            {
                order = i + 1,
                collector = PlanRules.Collector(x.Tool),
                target = x.Test.Path,
                returnCode = x.Record.ExitCode,
                timedOut = x.Record.TimedOut,
                trxFiles = Results(x.Record),
                coverageArtifacts = Coverage(x.Record).Select(y => new
                {
                    path = y, sha256 = Hash(directory, y), target = x.Test.Path, framework = Prepared.Framework ?? string.Empty
                })
            }),
            merge = new
            {
                status = status is "Merged" or "MergeFailed" ? status : "NotAttempted",
                inputArtifacts = inputs,
                duplicateArtifacts = merged == null ? [] : Records.SelectMany(Coverage).Except(inputs).ToList(),
                rawOutput = $"{PlanWriter.CoverageFolder}/merged_{Prepared.RunId}_raw{CoverageEnding}",
                normalizedOutput = $"{PlanWriter.CoverageFolder}/report_{Prepared.RunId}/Cobertura.xml"
            }
        };
        return JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string DescriptionFile(string runId)
    {
        return $"collection_{runId}.json";
    }

    private static string WithoutCoverage(IReadOnlyList<CommandRecord> tries)
    {
        if (tries.All(x => x.ExitCode != 0 && Results(x).Count == 0)) return "ProviderUnavailable";
        return tries.Any(x => x.ExitCode != 0) ? "CollectionFailed" : "NoArtifact";
    }

    private string Reason(string status, IReadOnlyList<(PlannedTest Test, Models.Code.CoverageCollectorType Tool, CommandRecord Record)> tries, string directory)
    {
        var reasons = new List<string>();
        if (status == "MergeFailed") reasons.Add("Current-run coverage artifacts could not be merged.");
        else if (Records.All(x => Results(x).Count == 0)) reasons.Add("No current-run TRX test results were produced.");
        else if (!HasCoverage) reasons.Add("Collectors completed without a current-run coverage artifact.");
        else
            reasons.AddRange(Prepared.Tests
                .Where(x => tries.Where(y => y.Test == x).All(y => Coverage(y.Record).Count == 0))
                .Select(x => $"{x.Path} left no coverage."));
        reasons.AddRange(tries
            .Where(x => Coverage(x.Record) is { Count: > 0 } files && files.All(y => IsEmpty(directory, y)))
            .Select(x => $"The coverage file of {x.Test.Path} is empty."));
        reasons.AddRange(tries.Where(x => x.Record.TimedOut).Select(x => $"The time limit ended the tests of {x.Test.Path}."));
        return string.Join(' ', reasons);
    }

    private static IReadOnlyList<string> Coverage(CommandRecord record)
    {
        return record.Results.Where(x => x.EndsWith(CoverageEnding, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static IReadOnlyList<string> Results(CommandRecord record)
    {
        return record.Results.Where(x => x.EndsWith(ResultEnding, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Whether it is there and names no assembly. A tool that couldn't start its profiler leaves such a file.</summary>
    private static bool IsEmpty(string directory, string path)
    {
        var file = Path.Combine(directory, path);
        return File.Exists(file) && !File.ReadLines(file).Any(x => x.Contains("<package ", StringComparison.OrdinalIgnoreCase));
    }

    private static string Hash(string directory, string path)
    {
        var file = Path.Combine(directory, path);
        if (!File.Exists(file)) return string.Empty;
        using var content = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(content));
    }
}
