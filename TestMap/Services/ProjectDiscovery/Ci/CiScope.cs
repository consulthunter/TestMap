using System.Text.RegularExpressions;

namespace TestMap.Services.ProjectDiscovery.Ci;

internal static class CiText
{
    /// <summary>Stands in a text for a part that can't be read for certain.</summary>
    public const char Unknown = '\uFFFF';

    public static bool IsKnown(this string text)
    {
        return !text.Contains(Unknown);
    }
}

/// <summary>
/// The values that <c>${{ … }}</c> can stand for at one place in a workflow: the matrix, the environment and the
/// inputs. Everything else, such as an event or a secret, is unknown.
/// </summary>
internal sealed partial class CiScope
{
    private const int LongestCondition = 2000;

    public IReadOnlyDictionary<string, string> Matrix { get; init; } = Empty;
    public IReadOnlyDictionary<string, string> Inputs { get; init; } = Empty;
    public IReadOnlyDictionary<string, string> Env { get; init; } = Empty;

    /// <summary><c>linux</c>, <c>windows</c>, <c>macos</c> or empty.</summary>
    public string System { get; init; } = string.Empty;

    private static readonly Dictionary<string, string> Empty = [];

    public CiScope With(
        IReadOnlyDictionary<string, string>? matrix = null,
        IReadOnlyDictionary<string, string>? inputs = null,
        IReadOnlyDictionary<string, string>? env = null,
        string? system = null)
    {
        return new CiScope
        {
            Matrix = matrix ?? Matrix,
            Inputs = inputs ?? Inputs,
            Env = env ?? Env,
            System = system ?? System
        };
    }

    /// <summary>The text with every expression replaced by its value, or by <see cref="CiText.Unknown"/>.</summary>
    public string Resolve(string text)
    {
        return Expression().Replace(text, match => Value(match.Groups[1].Value) ?? CiText.Unknown.ToString());
    }

    /// <summary>Whether a condition holds, or null when the files alone don't say.</summary>
    public bool? Holds(string condition)
    {
        condition = condition.Trim();
        if (condition.StartsWith("${{", StringComparison.Ordinal) && condition.EndsWith("}}", StringComparison.Ordinal))
            condition = condition[3..^2];
        if (condition.Length > LongestCondition || condition.Contains("${{")) return null;
        return condition.Trim().Length == 0 ? true : Evaluate(condition);
    }

    private bool? Evaluate(string condition)
    {
        condition = condition.Trim();

        var either = SplitOutside(condition, "||");
        if (either.Count > 1)
        {
            var parts = either.Select(Evaluate).ToList();
            return parts.Contains(true) ? true : parts.Contains(null) ? null : false;
        }

        var all = SplitOutside(condition, "&&");
        if (all.Count > 1)
        {
            var parts = all.Select(Evaluate).ToList();
            return parts.Contains(false) ? false : parts.Contains(null) ? null : true;
        }

        if (condition.StartsWith('(') && condition.EndsWith(')')) return Evaluate(condition[1..^1]);

        foreach (var (sign, equal) in new[] { ("==", true), ("!=", false) })
        {
            var sides = SplitOutside(condition, sign);
            if (sides.Count != 2) continue;
            return Value(sides[0]) is { } left && Value(sides[1]) is { } right
                ? left.Equals(right, StringComparison.OrdinalIgnoreCase) == equal
                : null;
        }

        if (condition.StartsWith('!')) return !Evaluate(condition[1..]);

        // The question is what a run looks like in which everything before went well.
        return condition.Replace(" ", string.Empty) switch
        {
            "always()" or "success()" => true,
            "failure()" or "cancelled()" => false,
            _ => Value(condition) switch
            {
                null => null,
                "" or "false" or "0" => false,
                _ => true
            }
        };
    }

    private string? Value(string expression)
    {
        expression = expression.Trim();
        if (Literal().Match(expression) is { Success: true } literal) return literal.Groups[1].Value;
        if (expression is "true" or "false" || Number().IsMatch(expression)) return expression;

        var value = expression switch
        {
            "github.workspace" => CiPaths.Workspace,
            "runner.os" => System switch
            {
                "linux" => "Linux",
                "windows" => "Windows",
                "macos" => "macOS",
                _ => null
            },
            _ when expression.StartsWith("matrix.", StringComparison.Ordinal) => Matrix.GetValueOrDefault(expression[7..]),
            _ when expression.StartsWith("inputs.", StringComparison.Ordinal) => Inputs.GetValueOrDefault(expression[7..]),
            _ when expression.StartsWith("env.", StringComparison.Ordinal) => Env.GetValueOrDefault(expression[4..]),
            _ => null
        };
        return value?.IsKnown() == true ? value : null;
    }

    /// <summary>Splits at a sign that stands outside quotes and brackets.</summary>
    private static List<string> SplitOutside(string text, string sign)
    {
        var parts = new List<string>();
        var start = 0;
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\'') quoted = !quoted;
            if (quoted) continue;
            if (text[i] == '(') depth++;
            if (text[i] == ')') depth--;
            if (depth != 0 || string.CompareOrdinal(text, i, sign, 0, sign.Length) != 0) continue;
            parts.Add(text[start..i]);
            i += sign.Length - 1;
            start = i + 1;
        }

        parts.Add(text[start..]);
        return parts;
    }

    [GeneratedRegex(@"\$\{\{(.*?)\}\}", RegexOptions.Singleline)]
    private static partial Regex Expression();

    [GeneratedRegex("^'([^']*)'$")]
    private static partial Regex Literal();

    [GeneratedRegex(@"^\d+(\.\d+)?$")]
    private static partial Regex Number();
}
