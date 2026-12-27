using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using TestMap.Models;
using TestMap.Models.Experiment.Assertions;
using TestMap.Models.Testing;

namespace TestMap.Services.StaticAnalysis.Assertions;

public enum AssertionOperandShape
{
    Unknown,
    StaticArguments,
    NUnitConstraint,
    FluentReceiver,
    ShouldlyReceiver,
    ExceptionDelegate
}

public sealed record AssertionPatternMatch(
    string Framework,
    string Style,
    string MethodName,
    string MethodDisplay,
    AssertionRecognitionKind RecognitionKind,
    AssertionOperandShape OperandShape,
    AssertionKind Kind)
{
    /// <summary>Whether the operands of this assertion can be traced.</summary>
    public bool IsSupported => Kind != AssertionKind.Unknown && OperandShape != AssertionOperandShape.Unknown;
}

/// <summary>
/// Decides whether a call is an assertion, of which framework, and what kind of check it is. One call is one
/// assertion: x.Should().NotBeNull().And.Be(3) holds two, and Should() itself is none.
/// </summary>
public sealed class AssertionPatternCatalog
{
    public const string Version = AssertionLineagePolicy.CurrentCatalogVersion;

    internal const string CustomFramework = "LegacyOrCustom";

    private readonly ProjectAssertionList _projectAssertions;

    public AssertionPatternCatalog() : this(ProjectAssertionList.Empty)
    {
    }

    public AssertionPatternCatalog(ProjectAssertionList projectAssertions)
    {
        _projectAssertions = projectAssertions;
    }

    /// <summary>The catalog without any project's own assertions.</summary>
    public static AssertionPatternCatalog Shared { get; } = new();

    /// <summary>The catalog with the assertions that the config lists for this project.</summary>
    public static AssertionPatternCatalog ForProject(ProjectModel project)
    {
        return new AssertionPatternCatalog(ProjectAssertionList.ForRepository(
            project.Config.TestingConfig, project.Owner, project.RepoName));
    }

    public AssertionPatternMatch? Match(IInvocationOperation invocation)
    {
        return invocation.Syntax is InvocationExpressionSyntax syntax
            ? Match(syntax, invocation.TargetMethod)
            : null;
    }

    public AssertionPatternMatch? Match(InvocationExpressionSyntax invocation, ISymbol? symbol)
    {
        return symbol is IMethodSymbol method
            ? MatchResolved(invocation, method)
            : MatchUnresolved(invocation);
    }

    private AssertionPatternMatch? MatchResolved(InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        var name = method.Name;
        var type = method.ContainingType?.Name ?? string.Empty;
        var ns = method.ContainingNamespace?.ToDisplayString() ?? string.Empty;

        AssertionPatternMatch Found(
            string framework,
            string style,
            AssertionKind kind,
            AssertionOperandShape shape = AssertionOperandShape.Unknown)
        {
            return new AssertionPatternMatch(
                framework,
                style,
                name,
                method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                AssertionRecognitionKind.Semantic,
                shape,
                kind);
        }

        if (IsIn(ns, "FluentAssertions") || IsIn(ns, "AwesomeAssertions"))
        {
            // Should(), Invoking(), 5.Seconds(), AssertionScope and the equivalency options are not checks.
            // Those are the methods of the ...Assertions types and of the extensions of these types.
            if (name == "Should" || !IsFluentAssertionType(type)) return null;

            // date.Should().BeLessThan(2.Days()).Before(other) checks nothing until Before().
            if (method.ReturnType.Name.EndsWith("RangeAssertions", StringComparison.Ordinal)) return null;

            // Until version 9, AwesomeAssertions kept the namespace and assembly name of FluentAssertions, so
            // nothing tells those versions apart and they are recorded as FluentAssertions.
            return Found(
                IsIn(ns, "AwesomeAssertions") ? "AwesomeAssertions" : "FluentAssertions",
                "Fluent",
                AssertionKindRules.ForFluent(name, invocation),
                FluentShape(name));
        }

        if (IsIn(ns, "Shouldly"))
        {
            var isCheck = type == "Should" || name.StartsWith("Should", StringComparison.Ordinal);
            return isCheck && name != "ShouldSatisfyAllConditions"
                ? Found("Shouldly", "Extension", AssertionKindRules.ForShouldly(name, invocation),
                    AssertionOperandShape.ShouldlyReceiver)
                : null;
        }

        if (FindClassicFramework(ns, type) is { } classic)
            return AssertionKindRules.IsClassicWithoutCheck(name)
                ? null
                : Found(classic, ClassicStyle(name), AssertionKindRules.ForClassic(name, invocation, method),
                    ClassicShape(name));

        if (FindMockFramework(ns, type, name) is { } mock) return Found(mock, "Mock", AssertionKind.Mock);
        if (FindSnapshotFramework(ns, name) is { } snapshot)
            return Found(snapshot, "Snapshot", AssertionKind.Snapshot);

        if (_projectAssertions.Find(name, invocation.ArgumentList.Arguments.Count) is { } listed)
            return Found("Project", "Listed", listed) with
            {
                RecognitionKind = AssertionRecognitionKind.SyntacticFallback
            };

        // Not a framework we know. Recognition has to rest on the declaring type and never on the method's
        // name alone: names such as Contains, Single, All and Empty are ordinary calls as well
        // (string.Contains, list.Single), and matching those counts an assertion's operands as assertions.
        if (name == "Should" || !type.Contains("Assert", StringComparison.OrdinalIgnoreCase)) return null;

        return Found(CustomFramework, "Fallback", AssertionKind.Unknown) with
        {
            RecognitionKind = AssertionRecognitionKind.SyntacticFallback
        };
    }

    /// <summary>
    /// A call that doesn't bind, usually because a package of the test project is missing. Only the way the
    /// call is written can tell: Assert.Equal(...), x.Should().Be(...), x.ShouldBe(...).
    /// </summary>
    private AssertionPatternMatch? MatchUnresolved(InvocationExpressionSyntax invocation)
    {
        var name = CSharpAnalysisRules.ExtractInvocationMethodName(invocation);

        AssertionPatternMatch Found(AssertionKind kind)
        {
            return new AssertionPatternMatch(
                CustomFramework,
                "Fallback",
                name,
                name,
                AssertionRecognitionKind.SyntacticFallback,
                AssertionOperandShape.Unknown,
                kind);
        }

        if (_projectAssertions.Find(name, invocation.ArgumentList.Arguments.Count) is { } listed)
            return Found(listed);

        if (name is "Should" or "ShouldSatisfyAllConditions") return null;
        if (name.StartsWith("Should", StringComparison.Ordinal))
            return Found(AssertionKindRules.ForShouldly(name, invocation));

        var receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
        if (receiver == null) return null;
        if (HasShouldInChain(receiver)) return Found(AssertionKindRules.ForFluent(name, invocation));

        var receiverName = receiver switch
        {
            SimpleNameSyntax simple => simple.Identifier.Text,
            MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
            _ => string.Empty
        };
        if (receiverName is "Assert" or "ClassicAssert" or "CollectionAssert" or "StringAssert")
            return AssertionKindRules.IsClassicWithoutCheck(name)
                ? null
                : Found(AssertionKindRules.ForClassic(name, invocation, null));

        return receiverName.Contains("Assert", StringComparison.OrdinalIgnoreCase)
            ? Found(AssertionKind.Unknown)
            : null;
    }

    private static bool HasShouldInChain(ExpressionSyntax receiver)
    {
        for (ExpressionSyntax? current = receiver; current != null;)
            switch (current)
            {
                case InvocationExpressionSyntax invocation:
                    if (CSharpAnalysisRules.ExtractInvocationMethodName(invocation) == "Should") return true;
                    current = invocation.Expression;
                    break;
                case MemberAccessExpressionSyntax member:
                    current = member.Expression;
                    break;
                default:
                    current = null;
                    break;
            }

        return false;
    }

    private static bool IsIn(string ns, string root)
    {
        return ns.StartsWith(root, StringComparison.Ordinal);
    }

    private static bool IsFluentAssertionType(string type)
    {
        return type.EndsWith("Assertions", StringComparison.Ordinal) ||
               type.EndsWith("AssertionsExtensions", StringComparison.Ordinal) ||
               (type.EndsWith("AssertionExtensions", StringComparison.Ordinal) && type != "AssertionExtensions");
    }

    private static string? FindClassicFramework(string ns, string type)
    {
        // Assert, ClassicAssert, CollectionAssert, StringAssert, FileAssert, DirectoryAssert
        if (!type.EndsWith("Assert", StringComparison.Ordinal)) return null;
        if (IsIn(ns, "Xunit")) return "xUnit";
        if (IsIn(ns, "NUnit.Framework")) return "NUnit";
        return IsIn(ns, "Microsoft.VisualStudio.TestTools.UnitTesting") ? "MSTest" : null;
    }

    private static string? FindMockFramework(string ns, string type, string name)
    {
        if (IsIn(ns, "Moq")) return name.StartsWith("Verify", StringComparison.Ordinal) ? "Moq" : null;
        if (IsIn(ns, "NSubstitute"))
            return name is "Received" or "ReceivedWithAnyArgs" or "DidNotReceive" or "DidNotReceiveWithAnyArgs" ||
                   (type == "Received" && name == "InOrder")
                ? "NSubstitute"
                : null;

        return IsIn(ns, "FakeItEasy") &&
               (name.StartsWith("MustHaveHappened", StringComparison.Ordinal) ||
                name.StartsWith("MustNotHaveHappened", StringComparison.Ordinal))
            ? "FakeItEasy"
            : null;
    }

    private static string? FindSnapshotFramework(string ns, string name)
    {
        if (IsIn(ns, "Verify"))
            return name.StartsWith("Verify", StringComparison.Ordinal) ||
                   name.StartsWith("Throws", StringComparison.Ordinal)
                ? "Verify"
                : null;

        return IsIn(ns, "Snapshooter") && name.StartsWith("Match", StringComparison.Ordinal) ? "Snapshooter" : null;
    }

    private static string ClassicStyle(string name)
    {
        if (name.StartsWith("That", StringComparison.Ordinal)) return "Constraint";
        return RunsDelegate(name) ? "Exception" : "Classic";
    }

    private static AssertionOperandShape ClassicShape(string name)
    {
        if (name.StartsWith("That", StringComparison.Ordinal)) return AssertionOperandShape.NUnitConstraint;
        return RunsDelegate(name) ? AssertionOperandShape.ExceptionDelegate : AssertionOperandShape.StaticArguments;
    }

    private static AssertionOperandShape FluentShape(string name)
    {
        return RunsDelegate(name) ? AssertionOperandShape.ExceptionDelegate : AssertionOperandShape.FluentReceiver;
    }

    private static bool RunsDelegate(string name)
    {
        return name.Contains("Throw", StringComparison.Ordinal) || name.StartsWith("Catch", StringComparison.Ordinal);
    }
}
