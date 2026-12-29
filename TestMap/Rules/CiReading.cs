using TestMap.Models.Code;

namespace TestMap.Rules;

/// <summary>What the GitHub Actions workflows of a repository say about its tests.</summary>
/// <param name="Jobs">Every job that runs <c>dotnet test</c>, one for each combination of its matrix.</param>
/// <param name="Notes">What was left out and where, such as a test script or a shared workflow.</param>
public sealed record CiReading(IReadOnlyList<CiTestJob> Jobs, IReadOnlyList<string> Notes)
{
    public static CiReading None { get; } = new([], ["The workflow files weren't read."]);
}

/// <param name="File">From the top of the repository.</param>
public sealed record CiPlace(string File, int Line)
{
    public override string ToString()
    {
        return $"{File}, line {Line}";
    }
}

/// <summary>One job, with one combination of its matrix. A text is empty when the job doesn't say.</summary>
public sealed record CiTestJob
{
    public required string Name { get; init; }

    /// <summary>The workflow that calls the one with the test command. Empty when it is the same file.</summary>
    public string CalledFrom { get; init; } = string.Empty;

    /// <summary><c>linux</c>, <c>windows</c>, <c>macos</c>, or empty when it can't be told.</summary>
    public string System { get; init; } = string.Empty;

    public required CiPlace SystemPlace { get; init; }

    /// <summary>The SDK versions set up before the tests, as they are written, such as <c>8.0.x</c>.</summary>
    public IReadOnlyList<string> Sdks { get; init; } = [];

    /// <summary>Where the newest of them stands.</summary>
    public CiPlace? SdkPlace { get; init; }

    /// <summary>Why the SDK can't be told. Empty when it can, or when the job sets none up.</summary>
    public string SdkProblem { get; init; } = string.Empty;

    /// <summary>The workflow runs for a push or a pull request, and not only for a release or by hand.</summary>
    public bool RunsOnChanges { get; init; }

    /// <summary>The job or its tests have a condition that can't be decided from the files.</summary>
    public bool HasOpenCondition { get; init; }

    public required IReadOnlyList<CiTestCommand> Commands { get; init; }
}

/// <summary>One <c>dotnet test</c> in a job. The values have been checked and are safe to pass on.</summary>
public sealed record CiTestCommand
{
    public required CiPlace Place { get; init; }

    /// <summary>Why this command can't be used. Empty when it can.</summary>
    public string Problem { get; init; } = string.Empty;

    /// <summary>The solution or the project that it runs, from the top of the repository.</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>The projects that it runs, from the top of the repository.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];

    public string Framework { get; init; } = string.Empty;
    public string Configuration { get; init; } = string.Empty;

    /// <summary>The value of <c>--filter</c>, which only leaves tests out by name or category.</summary>
    public string Filter { get; init; } = string.Empty;

    /// <summary>The coverage tool that it asks for. Unknown when it asks for none, or for another one.</summary>
    public CoverageCollectorType Collector { get; init; }

    /// <summary>What the command also has, could matter, and isn't used.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
}
