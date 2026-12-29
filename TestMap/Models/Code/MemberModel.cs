namespace TestMap.Models.Code;

public class MemberModel(
    List<string> attributes,
    List<string> modifiers,
    Location location,
    int id = 0,
    int objectEntityId = 0,
    string name = "",
    string kind = "",
    string docString = "",
    string fullString = "",
    bool isTestMember = false,
    bool isGenerated = false,
    string signature = "",
    string originKind = MemberOrigin.Baseline,
    int? originAttemptId = null)
{
    public int Id { get; set; } = id;
    public int ObjectEntityId { get; set; } = objectEntityId;
    public string Name { get; set; } = name;
    public string Kind { get; set; } = kind;
    public List<string> Attributes { get; set; } = attributes;
    public List<string> Modifiers { get; set; } = modifiers;
    public string DocString { get; set; } = docString;
    public string FullString { get; set; } = fullString;
    public bool IsTestMember { get; set; } = isTestMember;

    /// <summary>The framework of a test. Empty for anything else, and for a test whose framework isn't known.</summary>
    public string TestFramework { get; set; } = string.Empty;

    /// <summary>How the test was found, one of <see cref="TestDetectionSource"/>. Empty when it isn't one.</summary>
    public string TestDetection { get; set; } = string.Empty;

    /// <summary>What decided that this is a test, and why its framework isn't known if it isn't.</summary>
    public string TestDetectionReason { get; set; } = string.Empty;

    public bool IsGenerated { get; set; } = isGenerated;
    public string Signature { get; set; } = signature;
    public string OriginKind { get; set; } = originKind;
    public int? OriginAttemptId { get; set; } = originAttemptId;
    public Location Location { get; set; } = location;
    public string ContentHash => Utilities.Utilities.ComputeMemberIdentityHash(ObjectEntityId, Name, Kind, FullString);
}
