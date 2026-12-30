using System.Text;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Repositories.MutationTesting;

/// <summary>
/// Where the methods are in a file as a report describes it. The database has the place of a method in the repository.
/// An attempt that adds a line above it moves it, so it is looked up by its text, in which spaces don't count.
/// </summary>
internal sealed class ReportedCode
{
    private readonly List<Place> _places;

    private ReportedCode(List<Place> places)
    {
        _places = places;
    }

    /// <param name="source">The file in the report. Without it, the methods are where the database has them.</param>
    /// <param name="members">The methods of the file. One whose text isn't in the source is left out.</param>
    public static ReportedCode Read(string? source, IEnumerable<MemberEntity> members)
    {
        var places = new List<Place>();
        var (text, lines) = WithoutSpaces(source ?? string.Empty);
        // The methods below an added line all moved by the same number of lines.
        var moved = 0;
        foreach (var member in members.OrderBy(x => x.Location.StartLineNumber).ThenBy(x => x.Id))
        {
            var saved = member.Location;
            var wanted = WithoutSpaces(member.FullString).Text;
            if (text.Length == 0 || wanted.Length == 0)
            {
                places.Add(new Place(member, saved.StartLineNumber, saved.EndLineNumber));
                continue;
            }

            // The row of an attempt has its place in the attempt's code.
            var isOfRepository = member.OriginKind == MemberOrigin.Baseline;
            var expected = saved.StartLineNumber + (isOfRepository ? moved : 0);
            Place? nearest = null;
            for (var at = text.IndexOf(wanted, StringComparison.Ordinal);
                 at >= 0;
                 at = text.IndexOf(wanted, at + 1, StringComparison.Ordinal))
                if (nearest == null || Math.Abs(lines[at] - expected) < Math.Abs(nearest.FirstLine - expected))
                    nearest = new Place(member, lines[at], lines[at + wanted.Length - 1]);

            if (nearest == null) continue;
            if (isOfRepository) moved = nearest.FirstLine - saved.StartLineNumber;
            places.Add(nearest);
        }

        return new ReportedCode(places);
    }

    /// <summary>The smallest method around the line, which counts from 0.</summary>
    public Place? At(int line)
    {
        return _places
            .Where(x => x.FirstLine <= line && line <= x.LastLine)
            .OrderBy(x => x.LastLine - x.FirstLine)
            .ThenBy(x => x.Member.Id)
            .FirstOrDefault();
    }

    /// <returns>The text, and for each of its characters the line that it was on.</returns>
    private static (string Text, List<int> Lines) WithoutSpaces(string value)
    {
        var text = new StringBuilder(value.Length);
        var lines = new List<int>(value.Length);
        var line = 0;
        foreach (var character in value)
        {
            if (character == '\n') line++;
            // The mark at the start of some files isn't a space for .NET.
            if (char.IsWhiteSpace(character) || character == '\uFEFF') continue;
            text.Append(character);
            lines.Add(line);
        }

        return (text.ToString(), lines);
    }

    /// <param name="FirstLine">Counted from 0, in the report's code.</param>
    /// <param name="LastLine">The last line that is still in the method.</param>
    public sealed record Place(MemberEntity Member, int FirstLine, int LastLine);
}
