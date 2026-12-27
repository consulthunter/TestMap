using TestMap.Models.Code;

namespace TestMap.Rules;

/// <summary>Where an answer about the environment came from, in the order that TestMap asks.</summary>
public static class EnvironmentSources
{
    /// <summary>The project's own CI. Nothing reads it yet (issue #45), so no answer has this source.</summary>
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

    /// <summary>The file names of the solutions whose tests run.</summary>
    public required IReadOnlyList<string> Solutions { get; init; }

    /// <summary>The projects in those solutions.</summary>
    public required IReadOnlyList<CSharpProjectModel> Projects { get; init; }

    /// <summary>
    /// The answers that the project's CI gives, by question. Every rule asks here first. It stays empty until
    /// TestMap reads the workflow files (issue #45), which also has to hand a CI's own test command to the
    /// runner: today only the system and the framework steer the run.
    /// </summary>
    public IReadOnlyDictionary<string, EnvironmentAnswer> Ci { get; init; } =
        new Dictionary<string, EnvironmentAnswer>();
}

/// <summary>The environment of one repository: every answer, and the two that steer the run.</summary>
public sealed class RepositoryEnvironment
{
    public required IReadOnlyList<EnvironmentAnswer> Answers { get; init; }

    public bool RequiresWindows => ValueOf(EnvironmentRules.OperatingSystemId) == EnvironmentRules.Windows;

    /// <summary>The framework given to <c>dotnet test</c>, or null when each project runs its own.</summary>
    public string? TargetFramework =>
        ValueOf(EnvironmentRules.TargetFrameworkId) is var value && value != EnvironmentRules.EveryFramework
            ? value
            : null;

    private string ValueOf(string question)
    {
        return Answers.Single(x => x.Question == question).Value;
    }
}
