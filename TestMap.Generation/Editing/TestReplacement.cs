using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Generation;
using TestMap.Services.StaticAnalysis;

namespace TestMap.Generation.Editing;

/// <param name="Outcome">One word for it.</param>
/// <param name="Problem">What to tell whoever wrote the patch. Null when the file has it.</param>
internal sealed record ReplacedTest(string Outcome, string? Problem, int AddedUsings = 0);

/// <summary>
/// Puts a new version of a test in the place of the old one. The rest of the file stays as it is, to the letter, so that the
/// patch shows what was changed and nothing else.
/// </summary>
internal static class TestReplacement
{
    public const string Success = "Success";

    internal static ReplacedTest MalformedUsing { get; } =
        new("MalformedUsing", "An entry of usingsToAdd isn't the name of a namespace.");

    public static ReplacedTest Apply(
        CandidateMethodContext context, string testName, BasicExtensionPatch patch)
    {
        if (!File.Exists(context.TestFilePath))
            return new ReplacedTest("TestFileMissing", $"The test file '{context.TestFilePath}' isn't there.");

        var bytes = File.ReadAllBytes(context.TestFilePath);
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
        var text = reader.ReadToEnd();
        var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        var type = TypeId.Find<TypeDeclarationSyntax>(root, context.TestClassId, context.TestClassName);
        if (type == null)
            return new ReplacedTest("TargetClassMissing", $"The test class '{context.TestClassName}' isn't in '{context.TestFilePath}'.");

        // Overloads share a name, and the line tells them apart.
        var line = context.TestLocation?.StartLine;
        var old = type.Members.OfType<MethodDeclarationSyntax>()
            .Where(x => x.Identifier.Text == testName)
            .MinBy(x => line == null ? 0 : Math.Abs(x.GetLocation().GetLineSpan().StartLinePosition.Line - line.Value));
        if (old == null) return new ReplacedTest("TargetTestMissing", $"The test '{testName}' isn't in '{context.TestClassName}'.");

        if (Parse(patch.TestMethod) is not MethodDeclarationSyntax test)
            return new ReplacedTest("MalformedTestMethod", "testMethod isn't one C# method.");
        if (test.Identifier.Text != testName)
            return new ReplacedTest("RenamedTest", $"The test has to keep the name '{testName}', and testMethod has '{test.Identifier.Text}'.");

        var known = type.Members.SelectMany(NamesOf).ToHashSet(StringComparer.Ordinal);
        List<MemberDeclarationSyntax> added = [test];
        foreach (var code in patch.HelperMethodsToAdd)
        {
            if (Parse(code) is not { } member || NamesOf(member).FirstOrDefault() is not { } name)
                return new ReplacedTest("MalformedHelper", "An entry of helperMethodsToAdd isn't one C# method, property or field.");
            if (!known.Add(name))
                return new ReplacedTest("DuplicateHelper", $"'{name}' of helperMethodsToAdd is already in the class '{context.TestClassName}'.");
            added.Add(member);
        }

        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var place = text.LastIndexOf('\n', Math.Max(0, old.SpanStart - 1)) + 1;
        var indent = text[place..old.SpanStart];
        if (indent.Trim().Length > 0) indent = string.Empty;

        // A comment above the old test stays, unless the new one brings its own.
        var start = HasComment(test) ? StartOfComment(old, text) : old.SpanStart;
        var members = string.Join(newLine + newLine + indent, added.Select(x => Write(x, indent, newLine)));
        var result = text[..start] + members + text[old.Span.End..];

        var usings = UsingsToAdd(root, patch.UsingsToAdd);
        if (usings == null) return MalformedUsing;

        File.WriteAllText(context.TestFilePath, WithUsings(result, root, usings, newLine), EncodingOf(bytes, reader));
        return new ReplacedTest(Success, null, usings.Count);
    }

    /// <returns>The member, or null when the text isn't exactly one.</returns>
    internal static MemberDeclarationSyntax? Parse(string code)
    {
        var members = CSharpSyntaxTree.ParseText($"class C\n{{\n{code}\n}}").GetCompilationUnitRoot();
        return members is { Members: [ClassDeclarationSyntax { Members: [var member] }] } &&
               !members.GetDiagnostics().Any(x => x.Severity == DiagnosticSeverity.Error)
            ? member
            : null;
    }

    internal static IEnumerable<string> NamesOf(MemberDeclarationSyntax member)
    {
        return member switch
        {
            MethodDeclarationSyntax x => [x.Identifier.Text],
            PropertyDeclarationSyntax x => [x.Identifier.Text],
            BaseFieldDeclarationSyntax x => x.Declaration.Variables.Select(y => y.Identifier.Text),
            BaseTypeDeclarationSyntax x => [x.Identifier.Text],
            _ => []
        };
    }

    internal static bool HasComment(MemberDeclarationSyntax member)
    {
        return member.GetLeadingTrivia().Any(IsComment);
    }

    internal static int StartOfComment(MethodDeclarationSyntax member, string text)
    {
        var first = member.GetLeadingTrivia().FirstOrDefault(IsComment);
        if (!IsComment(first)) return member.SpanStart;

        // The span of a documentation comment starts after its first slashes.
        return first.FullSpan.Start is var full && text[full] == '/' ? full : first.SpanStart;
    }

    private static bool IsComment(SyntaxTrivia trivia)
    {
        return trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or
            SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia;
    }

    /// <summary>The text of a member with the indentation of the place that it goes to, except inside of strings.</summary>
    internal static string Write(MemberDeclarationSyntax member, string indent, string newLine)
    {
        var tree = member.SyntaxTree.GetText();
        var start = member is MethodDeclarationSyntax method && HasComment(method)
            ? StartOfComment(method, tree.ToString())
            : member.SpanStart;
        var firstLine = tree.Lines.GetLineFromPosition(start).LineNumber;
        var lastLine = tree.Lines.GetLineFromPosition(member.Span.End).LineNumber;
        var lines = Enumerable.Range(firstLine, lastLine - firstLine + 1)
            .Select(number =>
            {
                var line = tree.Lines[number];
                var from = number == firstLine ? start : line.Start;
                var to = number == lastLine ? member.Span.End : line.End;
                return (Text: tree.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(from, to)),
                    IsInString: number != firstLine && IsInsideToken(member, line.Start));
            })
            .ToList();

        var depth = lines.Skip(1)
            .Where(x => !x.IsInString && x.Text.Trim().Length > 0)
            .Select(x => x.Text.Length - x.Text.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();
        return string.Join(newLine, lines.Select((x, index) =>
            index == 0 || x.IsInString ? x.Text
            : x.Text.Trim().Length == 0 ? string.Empty
            : indent + x.Text[depth..]));
    }

    private static bool IsInsideToken(SyntaxNode member, int position)
    {
        var token = member.SyntaxTree.GetRoot().FindToken(position);
        return token.SpanStart < position && position < token.Span.End;
    }

    /// <param name="code">The text with its changes, all of them below the usings of <paramref name="root"/>.</param>
    internal static string WithUsings(string code, CompilationUnitSyntax root, IReadOnlyList<string> usings, string newLine)
    {
        if (usings.Count == 0) return code;
        var lines = string.Join(newLine, usings.Select(x => $"using {x};"));
        return root.Usings.LastOrDefault() is { } after
            ? code.Insert(after.Span.End, newLine + lines)
            : code.Insert(root.GetFirstToken().SpanStart, lines + newLine + newLine);
    }

    /// <returns>Those that the file doesn't have, or null when one isn't a namespace.</returns>
    internal static List<string>? UsingsToAdd(CompilationUnitSyntax root, IReadOnlyList<string> asked)
    {
        var known = root.DescendantNodes(x => x is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<UsingDirectiveSyntax>()
            .Select(x => x.ToString()["using".Length..].TrimEnd(';').Trim())
            .ToHashSet(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var entry in asked)
        {
            var name = entry.Trim().TrimEnd(';').Trim();
            if (name.StartsWith("using ", StringComparison.Ordinal)) name = name["using ".Length..].Trim();
            if (name.Length == 0 || !known.Add(name)) continue;

            var parsed = CSharpSyntaxTree.ParseText($"using {name};").GetCompilationUnitRoot();
            if (parsed.Usings.Count != 1 || parsed.Members.Count > 0 || parsed.ContainsDiagnostics) return null;
            result.Add(name);
        }

        return result;
    }

    internal static Encoding EncodingOf(byte[] bytes, StreamReader reader)
    {
        var mark = reader.CurrentEncoding.GetPreamble();
        return mark.Length > 0 && bytes.AsSpan().StartsWith(mark) ? reader.CurrentEncoding : new UTF8Encoding(false);
    }
}
