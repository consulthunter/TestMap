using System.Text.Json.Serialization;

namespace TestMap.Models.Configuration;

/// <summary>What the tests of a method leave open.</summary>
public enum GapKinds
{
    /// <summary>A coverage gap or a mutation gap.</summary>
    Both,

    /// <summary>Lines that no test ran.</summary>
    Coverage,

    /// <summary>A mutant that a test reached, and that survived.</summary>
    Mutation
}

/// <summary>Which gaps a method needs to be chosen, and how many methods to take of each group.</summary>
public sealed class GapSelectionConfig
{
    private GapKinds? _kinds;

    public GapKinds Kinds
    {
        get => _kinds ?? GapKinds.Both;
        set => _kinds = value;
    }

    /// <summary>
    /// How many methods with a coverage gap to take. A method that has both gaps is one of these. Without numbers, the
    /// methods are drawn from all together, up to the candidate limit.
    /// </summary>
    public int? CoverageMethods { get; set; }

    /// <summary>How many methods to take that have only a mutation gap.</summary>
    public int? MutationMethods { get; set; }

    /// <summary>
    /// How many methods to take that no test reaches yet. Without this number an experiment takes none, because a first
    /// test gains more easily than one that adds to others. <see cref="Kinds"/> doesn't limit this group.
    /// </summary>
    public int? UntestedMethods { get; set; }

    /// <summary>Whether the config sets any of these, as opposed to leaving them at their default.</summary>
    [JsonIgnore]
    public bool IsNamed => _kinds != null || HasNumbers;

    [JsonIgnore] public bool HasNumbers => HasGapNumbers || UntestedMethods != null;

    private bool HasGapNumbers => CoverageMethods != null || MutationMethods != null;

    /// <summary>How many methods the numbers ask for together.</summary>
    [JsonIgnore]
    public int Total => (CoverageMethods ?? 0) + (MutationMethods ?? 0) + (UntestedMethods ?? 0);

    /// <summary>Stops when the numbers don't fit the kinds, because each way to guess what was meant gives another study.</summary>
    /// <param name="name">What the setting is called in the config.</param>
    public void Validate(string name)
    {
        if (CoverageMethods < 1 || MutationMethods < 1)
            throw new InvalidOperationException(
                $"{name}.{nameof(CoverageMethods)} and {name}.{nameof(MutationMethods)} have to be at least 1. To leave a " +
                $"group out, set {name}.{nameof(Kinds)} to the other one.");
        if (UntestedMethods < 1)
            throw new InvalidOperationException(
                $"{name}.{nameof(UntestedMethods)} has to be at least 1. Remove it to leave out the methods that no test reaches.");
        if (Kinds == GapKinds.Coverage && MutationMethods != null || Kinds == GapKinds.Mutation && CoverageMethods != null)
            throw new InvalidOperationException(
                $"{name}.{nameof(Kinds)} is '{Kinds}', so there is only one group. Remove the number for the other one.");
        if (Kinds != GapKinds.Mutation && HasGapNumbers && CoverageMethods == null)
            throw new InvalidOperationException(
                $"{name}.{nameof(MutationMethods)} is set, and {name}.{nameof(CoverageMethods)} isn't. Set both, or neither.");
        if (Kinds != GapKinds.Coverage && HasGapNumbers && MutationMethods == null)
            throw new InvalidOperationException(
                $"{name}.{nameof(CoverageMethods)} is set, and {name}.{nameof(MutationMethods)} isn't. Set both, or neither.");
    }
}
