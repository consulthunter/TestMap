using TestMap.Models.Results;

namespace TestMap.Services.TestExecution.Images;

/// <summary>The steps of making a repository's image, in order. A failure names the one it happened in.</summary>
public static class ImagePhase
{
    /// <summary>An image of the same commit is there, made by another recipe.</summary>
    public const string Changed = "changed";

    public const string Recipe = "recipe";
    public const string Source = "source";
    public const string Sdk = "sdk";
    public const string Restore = "restore";
    public const string Build = "build";
    public const string Tools = "tools";
    public const string Check = "check";
}

/// <summary>A repository gets no image. The message says why, for the results table.</summary>
public sealed class RepositoryImageException(string phase, string message, string evidence = "")
    : Exception(message)
{
    public string Phase { get; } = phase;
    public string Evidence { get; } = evidence;

    /// <summary>What is saved with the run, and shown in the results table.</summary>
    public FailureAnalysisModel ToFailureAnalysis()
    {
        return new FailureAnalysisModel
        {
            Stage = "image",
            Category = $"image_{Phase}",
            Summary = Message,
            RemediationSuggestion = "Read the docker log of this run, and image-check.json in the output folder.",
            Evidence = Evidence,
            Source = "repository image"
        };
    }
}
