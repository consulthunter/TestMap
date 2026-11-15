namespace TestMap.Models.Configuration.Experiment;

public sealed class CandidateCohortConfig
{
    /// <summary>
    /// Seed used when a run randomizes candidate selection without naming one. A fixed default
    /// keeps selection reproducible: a resumed run, the other lane, and a later study on the same
    /// commit draw the same candidates, and a larger CandidateLimit draws a superset.
    /// </summary>
    public const int DefaultRandomSeed = 20261115;

    public string? Id { get; set; }
    public CandidateCohortMode Mode { get; set; } = CandidateCohortMode.Disabled;
    public bool Randomize { get; set; } = true;
    public int? RandomSeed { get; set; }
}

public enum CandidateCohortMode
{
    Disabled,
    Create,
    Reuse
}
