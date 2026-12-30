namespace TestMap.Models.Code;

public class ObjectModel(
    List<string> attributes,
    List<string> modifiers,
    Location location,
    int id = 0,
    int fileId = 0,
    string @namespace = "",
    string name = "",
    string kind = "",
    string fullString = "",
    bool isTestObject = false,
    string testFramework = "",
    string signature = "")
{
    public int Id { get; set; } = id;
    public int FileId { get; set; } = fileId;
    public string Namespace { get; set; } = @namespace;
    public string Name { get; set; } = name;
    public string Kind { get; set; } = kind;
    public List<string> Modifiers { get; set; } = modifiers;
    public List<string> Attributes { get; set; } = attributes;
    public string FullString { get; set; } = fullString;
    public bool IsTestObject { get; set; } = isTestObject;
    public string TestFramework { get; set; } = testFramework;
    public Location Location { get; set; } = location;

    /// <summary>The compiler's id. It has the outer types and the number of type parameters: <c>T:Shop.Order.Line`1</c>.</summary>
    public string Signature { get; set; } = signature;

    public string OriginKind { get; set; } = MemberOrigin.Baseline;
    public int? OriginAttemptId { get; set; }
}