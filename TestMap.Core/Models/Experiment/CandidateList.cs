namespace TestMap.Models.Experiment;

/// <summary>A saved list of methods, tests or other things of one repository, for several runs that should work on the same ones.</summary>
public sealed class CandidateList
{
    public int SchemaVersion { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Repository { get; set; } = string.Empty;
    public string Commit { get; set; } = string.Empty;
    public string SavedAtUtc { get; set; } = string.Empty;

    /// <summary>How the methods were chosen. A run that uses the list must ask for the same.</summary>
    public CandidateListSelection Selection { get; set; } = new();

    /// <summary>In the order in which a run works on them.</summary>
    public List<ListedCandidate> Candidates { get; set; } = [];
}

public sealed class CandidateListSelection
{
    public string Task { get; set; } = string.Empty;
    public string Strategy { get; set; } = string.Empty;
    public int CandidateLimit { get; set; }
    public double MinCoverage { get; set; }
    public double MaxCoverage { get; set; }

    /// <summary>Which gaps a method needed (<see cref="Configuration.GapKinds"/>). Empty when the task doesn't ask for any.</summary>
    public string? Gaps { get; set; }

    /// <summary>How many methods to take of each group. Empty when they were drawn from all together.</summary>
    public int? CoverageMethods { get; set; }
    public int? MutationMethods { get; set; }

    /// <summary>How many methods to take that no test reaches. Empty when they weren't asked for.</summary>
    public int? UntestedMethods { get; set; }

    /// <summary>The test smells that tests were chosen for. Empty when the task isn't about smells.</summary>
    public string? Smells { get; set; }

    /// <summary>The seed of the random order. Empty when the order wasn't random.</summary>
    public int? RandomSeed { get; set; }

    /// <summary>The version of the rules that chose the methods.</summary>
    public string Rules { get; set; } = string.Empty;
}

/// <summary>What was chosen, named in a way that means the same in every database of the commit.</summary>
public sealed class ListedCandidate
{
    /// <summary>For a method or a test, its file from the top of the repository, with <c>/</c> between folders.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// The compiler's id, such as <c>M:App.Runner.Run(System.Int32)</c>. A group of tests or a bug has its name here, and no path.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The group that a method counted in when it was chosen. Empty when the task doesn't ask for gaps.</summary>
    public string? Group { get; set; }
}
