using System.Globalization;

namespace TestMap.Models.Experiment;

/// <summary>
/// One condition that a task has for an attempt besides passing tests, and whether it held. Each is saved by itself, so that
/// a study can count how often which one failed.
/// </summary>
/// <remarks>
/// A task can also save a number that no condition is about, such as the lines of test code. That one has a number before and
/// after, no <paramref name="Held"/> and no <paramref name="Detail"/>.
/// </remarks>
/// <param name="Name">The same in every attempt, such as <c>smell-gone</c>.</param>
/// <param name="Held">Null when it couldn't be looked at, for example because coverage is missing.</param>
/// <param name="Before">The number that it is about, without the attempt. Null when it isn't about a number.</param>
/// <param name="After">The same with the attempt.</param>
/// <param name="Detail">What was found, in words: what is missing or new, or why it isn't known.</param>
public sealed record AttemptCheck(string Name, bool? Held, double? Before = null, double? After = null, string Detail = "")
{
    /// <summary>Whether it is only a number, and nothing that can hold.</summary>
    public bool IsNumber => Held == null && Before != null && After != null && Detail.Length == 0;

    /// <summary>
    /// All of them in one text, such as <c>smell-gone=yes;mutants-kept=no;test-cases=4->3</c>, for the file of results.
    /// </summary>
    public static string Summarize(IEnumerable<AttemptCheck> checks)
    {
        return string.Join(";", checks.Select(x => $"{x.Name}={(x.IsNumber
            ? string.Create(CultureInfo.InvariantCulture, $"{x.Before:0.##}->{x.After:0.##}")
            : Describe(x.Held))}"));
    }

    private static string Describe(bool? held)
    {
        return held switch { true => "yes", false => "no", null => "unknown" };
    }

    public override string ToString()
    {
        var numbers = Before != null && After != null
            ? string.Create(CultureInfo.InvariantCulture, $" ({Before:0.##} before, {After:0.##} after)")
            : string.Empty;
        return $"{Name}: {(IsNumber ? "a number" : Describe(Held))}{numbers}{(Detail.Length > 0 ? $". {Detail}" : string.Empty)}";
    }
}
