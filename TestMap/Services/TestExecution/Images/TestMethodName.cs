using System.Text;
using System.Text.RegularExpressions;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// Reads the test method from the <c>TestMethod</c> of a TRX file. The shown name is no help, since it can be any
/// text.
///
/// The TRX logger cuts the full name that the test framework gives it into a class and a name, at a dot. xUnit and
/// MSTest give the class and the method. NUnit gives its own name for the case: with the arguments, such as
/// <c>N.C(1).T(2.5)</c>, where the cut can fall inside them, or with a custom name in place of the method.
/// </summary>
internal static partial class TestMethodName
{
    /// <returns>The class and the method, or null when that can't be told.</returns>
    public static string? Read(string? className, string? name)
    {
        if (string.IsNullOrWhiteSpace(className) || string.IsNullOrWhiteSpace(name)) return null;
        return WithoutArguments($"{className}.{name}") is { } method && ClassAndMethod().IsMatch(method) ? method : null;
    }

    /// <summary>Writes <c>Pair&lt;Int32,List&lt;String&gt;&gt;</c>, as NUnit names a generic class, the way the compiler does: <c>Pair`2</c>.</summary>
    public static string CountTypeArguments(string className)
    {
        var kept = new StringBuilder();
        var depth = 0;
        var count = 0;
        foreach (var c in className)
        {
            if (c == '<' && depth++ == 0) count = 1;
            else if (c == ',' && depth == 1) count++;
            else if (c == '>' && --depth == 0) kept.Append('`').Append(count);
            else if (depth == 0) kept.Append(c);
        }

        return depth == 0 ? kept.ToString() : className;
    }

    /// <summary>
    /// Takes out the brackets and what is in them. A dot or a bracket in a text argument doesn't count. Null when
    /// the brackets don't fit, or when text follows one: then it is no list of arguments.
    /// </summary>
    private static string? WithoutArguments(string fullName)
    {
        var kept = new StringBuilder();
        var depth = 0;
        var quote = '\0';
        var isAfterArguments = false;
        for (var i = 0; i < fullName.Length; i++)
        {
            var c = fullName[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
            }
            else if (depth > 0)
            {
                if (c is '"' or '\'') quote = c;
                else if (c == '(') depth++;
                else if (c == ')') isAfterArguments = --depth == 0;
            }
            else if (c == '(' && !isAfterArguments)
            {
                depth = 1;
            }
            else if (c is '(' or ')' || (isAfterArguments && c != '.'))
            {
                return null;
            }
            else
            {
                isAfterArguments = false;
                kept.Append(c);
            }
        }

        return depth == 0 && quote == '\0' ? kept.ToString() : null;
    }

    /// <summary>Names of C#, with nested and generic types. A custom name with a space or a dash isn't one.</summary>
    [GeneratedRegex(@"\A[\w+`<>,\[\]]+(?:\.[\w+`<>,\[\]]+)+\z")]
    private static partial Regex ClassAndMethod();
}
