namespace TestMap.Models.Experiment;

/// <summary>A saved list of methods of one repository, for several runs that should work on the same ones.</summary>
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
    public List<ListedMethod> Methods { get; set; } = [];
}

public sealed class CandidateListSelection
{
    public string Objective { get; set; } = string.Empty;
    public string Strategy { get; set; } = string.Empty;
    public int CandidateLimit { get; set; }
    public double MinCoverage { get; set; }
    public double MaxCoverage { get; set; }

    /// <summary>The seed of the random order. Empty when the order wasn't random.</summary>
    public int? RandomSeed { get; set; }

    /// <summary>The version of the rules that chose the methods.</summary>
    public string Rules { get; set; } = string.Empty;
}

/// <summary>A method, named in a way that means the same in every database of the commit.</summary>
public sealed class ListedMethod
{
    /// <summary>Its file, from the top of the repository, with <c>/</c> between folders.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>The compiler's id, such as <c>M:App.Runner.Run(System.Int32)</c>.</summary>
    public string Id { get; set; } = string.Empty;
}
