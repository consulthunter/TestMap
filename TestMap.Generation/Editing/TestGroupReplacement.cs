using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Services.StaticAnalysis;

namespace TestMap.Generation.Editing;

/// <summary>What a model answers when a group of tests should become smaller.</summary>
/// <param name="Tests">The tests that take the place of the whole group. One that isn't here any more is taken out.</param>
public sealed record TestGroupPatch(
    IReadOnlyList<string>? UsingsToAdd = null,
    IReadOnlyList<string>? HelperMethodsToAdd = null,
    IReadOnlyList<string>? Tests = null,
    string? IntegrationRationale = null);

/// <summary>
/// Puts new versions of some tests of a class in the place of the old ones. A test that keeps its name stays where it is, and one
/// that keeps its code too isn't touched. The rest of the file stays as it is, to the letter.
/// </summary>
internal static class TestGroupReplacement
{
    public static ReplacedTest Apply(CandidateMethodContext context, IReadOnlyList<GroupedTest> group, TestGroupPatch patch)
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

        var old = Find(type, group);
        if (old.Count < group.Count)
            return new ReplacedTest("TargetTestMissing", $"Not every test of the group is in '{context.TestClassName}'.");

        if (patch.Tests is not { Count: > 0 })
            return new ReplacedTest("MalformedTestMethod", "tests is empty. It has to have the tests that take the place of the group.");

        var others = type.Members.Except(old).SelectMany(TestReplacement.NamesOf).ToHashSet(StringComparer.Ordinal);
        List<MethodDeclarationSyntax> tests = [];
        foreach (var code in patch.Tests)
        {
            if (TestReplacement.Parse(code) is not MethodDeclarationSyntax test)
                return new ReplacedTest("MalformedTestMethod", "An entry of tests isn't one C# method.");
            if (test.AttributeLists.Count == 0)
                return new ReplacedTest("MalformedTestMethod", $"'{test.Identifier.Text}' of tests has no attribute that makes it a test.");
            if (others.Contains(test.Identifier.Text))
                return new ReplacedTest("DuplicateTest", $"'{test.Identifier.Text}' of tests is already in the class '{context.TestClassName}'.");
            tests.Add(test);
        }

        var known = others.Concat(tests.Select(x => x.Identifier.Text)).ToHashSet(StringComparer.Ordinal);
        List<MemberDeclarationSyntax> helpers = [];
        foreach (var code in patch.HelperMethodsToAdd ?? [])
        {
            if (TestReplacement.Parse(code) is not { } member || TestReplacement.NamesOf(member).FirstOrDefault() is not { } name)
                return new ReplacedTest("MalformedHelper", "An entry of helperMethodsToAdd isn't one C# method, property or field.");
            if (!known.Add(name))
                return new ReplacedTest("DuplicateHelper", $"'{name}' of helperMethodsToAdd is already in the class '{context.TestClassName}'.");
            helpers.Add(member);
        }

        var usings = TestReplacement.UsingsToAdd(root, patch.UsingsToAdd ?? []);
        if (usings == null) return TestReplacement.MalformedUsing;

        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var edits = Plan(old, tests, helpers, text, newLine);
        var result = edits
            .OrderByDescending(x => x.Start)
            .Aggregate(text, (code, edit) => code[..edit.Start] + edit.Text + code[edit.End..]);
        File.WriteAllText(
            context.TestFilePath, TestReplacement.WithUsings(result, root, usings, newLine), TestReplacement.EncodingOf(bytes, reader));
        return new ReplacedTest(TestReplacement.Success, null, usings.Count);
    }

    /// <summary>The tests of the group in the order of the file. The line tells overloads apart.</summary>
    private static List<MethodDeclarationSyntax> Find(TypeDeclarationSyntax type, IReadOnlyList<GroupedTest> group)
    {
        var left = type.Members.OfType<MethodDeclarationSyntax>().ToList();
        var found = new List<MethodDeclarationSyntax>();
        foreach (var test in group)
        {
            var method = left.Where(x => x.Identifier.Text == test.Name)
                .MinBy(x => Math.Abs(x.GetLocation().GetLineSpan().StartLinePosition.Line - test.Line));
            if (method == null) continue;
            left.Remove(method);
            found.Add(method);
        }

        return found.OrderBy(x => x.SpanStart).ToList();
    }

    private sealed record Edit(int Start, int End, string Text);

    private static List<Edit> Plan(
        List<MethodDeclarationSyntax> old, List<MethodDeclarationSyntax> tests, List<MemberDeclarationSyntax> helpers, string text,
        string newLine)
    {
        // A test that keeps its name takes its old place. Overloads are paired in their order.
        var places = new Dictionary<MethodDeclarationSyntax, MethodDeclarationSyntax>();
        foreach (var test in tests)
            if (old.FirstOrDefault(x => x.Identifier.Text == test.Identifier.Text && !places.ContainsKey(x)) is { } place)
                places[place] = test;
        var added = tests.Except(places.Values).Concat<MemberDeclarationSyntax>(helpers).ToList();

        // What is new goes where a test went away, or behind the last one.
        var removed = old.Where(x => !places.ContainsKey(x)).ToList();
        var host = added.Count == 0 ? null : removed.FirstOrDefault(x => tests.Count > places.Count) ?? old[^1];

        var edits = new List<Edit>();
        foreach (var method in old)
        {
            var indent = IndentOf(method, text);
            List<string> code = [];
            var start = method.SpanStart;
            if (places.TryGetValue(method, out var test))
            {
                if (test.ToString().ReplaceLineEndings() == method.ToString().ReplaceLineEndings())
                {
                    code.Add(method.ToString());
                }
                else
                {
                    if (TestReplacement.HasComment(test)) start = TestReplacement.StartOfComment(method, text);
                    code.Add(TestReplacement.Write(test, indent, newLine));
                }
            }

            if (method == host) code.AddRange(added.Select(x => TestReplacement.Write(x, indent, newLine)));
            if (code.Count > 0)
            {
                // The comment of a test that went away belongs to it.
                if (!places.ContainsKey(method)) start = StartOfOwnComment(method, text);
                edits.Add(new Edit(start, method.Span.End, string.Join(newLine + newLine + indent, code)));
            }
            else
            {
                edits.Add(Remove(method, text));
            }
        }

        return edits;
    }

    private static string IndentOf(MethodDeclarationSyntax method, string text)
    {
        var line = text.LastIndexOf('\n', Math.Max(0, method.SpanStart - 1)) + 1;
        var indent = text[line..method.SpanStart];
        return indent.Trim().Length == 0 ? indent : string.Empty;
    }

    /// <summary>Takes out the test with its comment, its line ends, and one of the empty lines around it.</summary>
    private static Edit Remove(MethodDeclarationSyntax method, string text)
    {
        var start = StartOfOwnComment(method, text);
        var line = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        if (text[line..start].Trim().Length > 0) return new Edit(start, method.Span.End, string.Empty);

        var end = text.IndexOf('\n', method.Span.End);
        if (end < 0 || text[method.Span.End..end].Trim().Length > 0) return new Edit(start, method.Span.End, string.Empty);

        end++;
        var next = text.IndexOf('\n', end);
        if (next >= 0 && text[end..next].Trim().Length == 0) return new Edit(line, next + 1, string.Empty);

        // The last member of the class has its empty line above.
        var above = line < 2 ? -1 : text.LastIndexOf('\n', line - 2) + 1;
        return above >= 0 && text[above..line].Trim().Length == 0
            ? new Edit(above, end, string.Empty)
            : new Edit(line, end, string.Empty);
    }

    /// <summary>A directive above the test, like <c>#region</c>, isn't part of it.</summary>
    private static int StartOfOwnComment(MethodDeclarationSyntax method, string text)
    {
        var directive = method.GetLeadingTrivia().LastOrDefault(x => x.IsDirective);
        var start = TestReplacement.StartOfComment(method, text);
        if (!directive.IsDirective || start >= directive.FullSpan.End) return start;

        var comment = method.GetLeadingTrivia().FirstOrDefault(x => x.SpanStart >= directive.FullSpan.End && !IsBlank(x));
        return IsBlank(comment) ? method.SpanStart : comment.FullSpan.Start;
    }

    private static bool IsBlank(SyntaxTrivia trivia)
    {
        return trivia.Kind() is SyntaxKind.None or SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia;
    }
}
