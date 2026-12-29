namespace TestMap.Services.TestExecution.Images;

/// <summary>One saved image of a repository, as it stands in the list beside the targets.</summary>
public sealed record SavedImage
{
    /// <summary>Owner and name, in lower case.</summary>
    public string Repository { get; init; } = string.Empty;

    public string Commit { get; init; } = string.Empty;

    /// <summary>The whole name in Docker, with the commit and the fingerprint of the recipe.</summary>
    public string Image { get; init; } = string.Empty;

    public string ImageId { get; init; } = string.Empty;

    /// <summary>The shared image that Stryker, the coverage tools and the runner in it came from.</summary>
    public string ToolsImageId { get; init; } = string.Empty;

    /// <summary>The versions of those tools. Another Stryker makes other mutants.</summary>
    public string Tools { get; init; } = string.Empty;

    public List<string> Sdks { get; init; } = [];
    public List<string> RuntimesOf { get; init; } = [];
    public string SavedAtUtc { get; init; } = string.Empty;

    /// <summary>What it adds to the .NET image it starts from, unpacked. Images can share some of it.</summary>
    public long SizeBytes { get; init; }

    public int Tests { get; init; }
    public int TestMethods { get; init; }

    /// <summary>Of the names of the test methods. A later run in the image has to find the same ones.</summary>
    public string TestMethodsSha256 { get; init; } = string.Empty;

    /// <summary>
    /// The tests that passed in one check run and failed in another: each by its assembly, class and name, or by its
    /// method for the cases whose names change. See <see cref="Rules.ImageRules.Flaky"/>.
    /// </summary>
    public List<string> Flaky { get; init; } = [];

    /// <summary>How many runs that rests on. 0 in an entry from before there was such a list: then nobody looked.</summary>
    public int CheckRuns { get; init; }

    /// <summary>The versions of the rules that chose what is in it, and kept it.</summary>
    public string Rules { get; init; } = string.Empty;
}
