namespace TestMap.Models.Code;

public class InvocationModel(
    Location location,
    int id = 0,
    int memberId = 0,
    int? invokedMemberId = null,
    string fullString = "",
    LinkKind linkKind = LinkKind.Direct)
{
    public int Id { get; set; } = id;
    public int MemberId { get; set; } = memberId;
    public int? InvokedMemberId { get; set; } = invokedMemberId;
    public string FullString { get; set; } = fullString;
    public Location Location { get; set; } = location;

    /// <summary><see cref="Code.LinkKind.Possible"/> when the call can run several methods, and this is one of them.</summary>
    public LinkKind LinkKind { get; set; } = linkKind;

    public string ContentHash => Utilities.Utilities.ComputeSha256(
        $"{MemberId}:{InvokedMemberId}:{Location.StartLineNumber}:{Location.BodyStartPosition}:{FullString}");
}
