using TestMap.Models.Code;

namespace TestMap.Rules;

/// <summary>Where an answer about the environment came from, in the order that TestMap asks.</summary>
public static class EnvironmentSources
{
    /// <summary>The project's own CI: the job that <see cref="CiRules.Job"/> chose.</summary>
    public const string Ci = "ci";

    public const string GlobalJson = "global.json";
    public const string ProjectFile = "project file";
    public const string Default = "default";
}

/// <summary>One answer about the environment that a repository's tests run in, and what it rests on.</summary>
/// <param name="Question">The id of the rule that answered.</param>
/// <param name="Source">One of <see cref="EnvironmentSources"/>.</param>
/// <param name="File">The file that decided, from the top of the repository. Empty for a default.</param>
/// <param name="Line">The line in that file, when one line decided.</param>
public sealed record EnvironmentAnswer(
    string Question,
    string Value,
    string Source,
    string File,
    int? Line,
    string Reason);

/// <summary>What the environment rules look at.</summary>
public sealed class EnvironmentInput
{
    public required string RepositoryDirectory { get; init; }

    /// <summary>The solutions to choose from, from the top of the repository.</summary>
    public required IReadOnlyList<string> Solutions { get; init; }

    /// <summary>The projects in each solution, all from the top of the repository. One that isn't here holds every project.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ProjectsIn { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The projects in those solutions.</summary>
    public required IReadOnlyList<CSharpProjectModel> Projects { get; init; }

    /// <summary>What the repository's workflow files say. Every rule asks the job chosen from them first.</summary>
    public CiReading Ci { get; init; } = CiReading.None;

    /// <summary>
    /// Gives the name for an image of the repository's own, from the .NET versions, the build configuration and the
    /// solutions or projects in it. Null when this run uses the shared one.
    /// </summary>
    public Func<ImageDotNet, string?, IReadOnlyList<string>, string>? RepositoryImage { get; init; }
}

/// <summary>The environment of one repository: every answer, and what steers the run.</summary>
public sealed class RepositoryEnvironment
{
    public required IReadOnlyList<EnvironmentAnswer> Answers { get; init; }

    public bool RequiresWindows => ValueOf(EnvironmentRules.OperatingSystemId) == EnvironmentRules.Windows;

    /// <summary>The framework given to <c>dotnet test</c>, or null when each project runs its own.</summary>
    public string? TargetFramework =>
        ValueOf(EnvironmentRules.TargetFrameworkId) is var value && value != EnvironmentRules.EveryFramework
            ? value
            : null;

    /// <summary>The build configuration that the project's CI tests, or null for the SDK's own default.</summary>
    public string? Configuration { get; init; }

    /// <summary>The filter that the project's CI tests with, or null.</summary>
    public string? Filter { get; init; }

    /// <summary>What is tested, with which coverage tool, and what is mutated.</summary>
    public required PlanChoices Choices { get; init; }

    /// <summary>What goes into the repository's own image, or null when it runs in the shared one.</summary>
    public ImageDotNet? ImageDotNet { get; init; }

    /// <summary>The test projects that the followed CI job doesn't run. Empty when it runs all, or without a job.</summary>
    public IReadOnlyList<string> NotRunByCi { get; init; } = [];

    /// <summary>What to warn about, or null.</summary>
    public string? Warning => NotRunByCi.Count == 0
        ? null
        : $"The CI job {ValueOf(CiRules.JobId)} runs only {ValueOf(CiRules.TestProjectsId)} test projects. " +
          $"It leaves out {string.Join(", ", NotRunByCi)}, which run with its settings all the same.";

    /// <summary>The image that the tests run in: a name of the repository's own, or <see cref="ImageRules.SharedImage"/>.</summary>
    public string Image => ValueOf(ImageRules.ImageId);

    private string ValueOf(string question)
    {
        return Answers.Single(x => x.Question == question).Value;
    }
}
