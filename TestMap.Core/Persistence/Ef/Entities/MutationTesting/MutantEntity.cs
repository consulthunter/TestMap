using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Entities.MutationTesting;

/// <summary>
/// A change that Stryker can make to the code, once for all reports. One in code that an attempt changed belongs to that
/// attempt.
/// </summary>
public class MutantEntity : IHasOrigin
{
    public int Id { get; set; }
    public int? MemberId { get; set; }

    /// <summary>The file, for a mutant whose method isn't known. Empty for the others: their method has it.</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>
    /// The place, with lines counted from the first line of the method, which is 0. So code above the method doesn't
    /// change it. Without a method, from the start of the file.
    /// </summary>
    public int StartLine { get; set; }

    public int StartColumn { get; set; }
    public int EndLine { get; set; }
    public int EndColumn { get; set; }
    public string MutatorName { get; set; } = string.Empty;
    public string OriginalCode { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;

    /// <summary>Of the method or file, the place, the mutator and the replacement. The same mutant gets no second row.</summary>
    public string ContentHash { get; set; } = string.Empty;

    public string OriginKind { get; set; } = MemberOrigin.Baseline;
    public int? OriginAttemptId { get; set; }
}
