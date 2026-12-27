using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Testing;

namespace TestMap.Services.StaticAnalysis.Assertions;

/// <summary>Counts what the assertions of a test check, one step into the helper methods it calls.</summary>
public sealed class AssertionStrengthAnalyzer
{
    private readonly AssertionPatternCatalog _catalog;

    public AssertionStrengthAnalyzer(AssertionPatternCatalog catalog)
    {
        _catalog = catalog;
    }

    /// <summary>Counts the assertions of a test that is part of a project.</summary>
    public AssertionCounts Analyze(MemberDeclarationSyntax test, SemanticModel semanticModel)
    {
        return AnalyzeTest(test, semanticModel);
    }

    /// <summary>
    /// Counts the assertions of a test that isn't part of a project, because it was never applied or doesn't
    /// compile. Nothing binds then, so the way each call is written decides.
    /// </summary>
    /// <returns>Null when the code holds no method with that name.</returns>
    public AssertionCounts? AnalyzeText(string code, string testMethodName)
    {
        // Models answer with a whole file, or with the method alone.
        var test = FindMethod(code, testMethodName) ??
                   FindMethod($"class Generated {{ {code}{Environment.NewLine} }}", testMethodName);
        return test == null ? null : AnalyzeTest(test, null);
    }

    private static MethodDeclarationSyntax? FindMethod(string code, string name)
    {
        return CSharpSyntaxTree.ParseText(code).GetRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(method => method.Identifier.Text == name);
    }

    private AssertionCounts AnalyzeTest(MemberDeclarationSyntax test, SemanticModel? semanticModel)
    {
        var counts = CountAttributes(test);
        foreach (var call in test.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var symbol = Resolve(call, semanticModel);
            var match = _catalog.Match(call, symbol);

            // What a helper checks says more than that its class has "Assert" in its name.
            if (match is null or { Framework: AssertionPatternCatalog.CustomFramework, Kind: AssertionKind.Unknown } &&
                CountHelper(call, symbol, semanticModel) is { Total: > 0 } inHelper)
                counts += inHelper with { InHelpers = inHelper.Total };
            else if (match != null)
                counts += AssertionInspector.Inspect(call, match);
        }

        return counts;
    }

    /// <summary>
    /// Checks that stand in the attributes or the signature: [ExpectedException], and NUnit's ExpectedResult,
    /// which compares what the test returns.
    /// </summary>
    private static AssertionCounts CountAttributes(MemberDeclarationSyntax test)
    {
        var counts = AssertionCounts.None;
        var attributes = test.AttributeLists.SelectMany(list => list.Attributes).ToList();
        if (attributes.Any(attribute => attribute.Name.ToString().Split('.').Last()
                is "ExpectedException" or "ExpectedExceptionAttribute"))
            counts += AssertionCounts.One(AssertionKind.Error);

        var expected = attributes
            .SelectMany(attribute => attribute.ArgumentList?.Arguments.ToList() ?? [])
            .Where(argument => argument.NameEquals?.Name.Identifier.Text == "ExpectedResult")
            .Select(argument => argument.Expression.Kind())
            .ToList();
        if (expected.Count > 0)
            return counts + AssertionCounts.One(
                expected.All(kind => kind == SyntaxKind.NullLiteralExpression) ? AssertionKind.Existence
                : expected.All(kind => kind is SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression)
                    ? AssertionKind.Boolean
                    : AssertionKind.Value);

        // The result is compared with something that isn't written here, such as a TestCaseData.
        var returned = (test as MethodDeclarationSyntax)?.ReturnType.ToString().Split('.').Last();
        return returned is null or "void" or "Task" or "ValueTask"
            ? counts
            : counts + AssertionCounts.One(AssertionKind.Unknown);
    }

    private AssertionCounts CountHelper(InvocationExpressionSyntax call, ISymbol? symbol, SemanticModel? semanticModel)
    {
        var (body, model, sameProject) = FindHelper(call, symbol, semanticModel);
        if (body == null) return AssertionCounts.None;

        var counts = AssertionCounts.None;
        foreach (var inner in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var match = _catalog.Match(inner, Resolve(inner, model));
            // Another project may be the code under test, so only a known framework makes it a test helper.
            if (match != null && (sameProject || match.Framework != AssertionPatternCatalog.CustomFramework))
                counts += AssertionInspector.Inspect(inner, match);
        }

        return counts;
    }

    private static (SyntaxNode? Body, SemanticModel? Model, bool SameProject) FindHelper(
        InvocationExpressionSyntax call,
        ISymbol? symbol,
        SemanticModel? semanticModel)
    {
        if (semanticModel == null)
        {
            // Without binding, only a method of the same file with that name and as many parameters.
            if (call.Expression is not SimpleNameSyntax name) return default;
            var arguments = call.ArgumentList.Arguments.Count;
            return (call.SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(
                method => method.Identifier.Text == name.Identifier.Text &&
                          method.ParameterList.Parameters.Count == arguments), null, true);
        }

        // A local function is part of the test, and its calls are counted there.
        if (symbol is not IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ReducedExtension } method)
            return default;
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        if (definition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } body) return default;

        var compilation = semanticModel.Compilation;
        if (compilation.ContainsSyntaxTree(body.SyntaxTree))
            return (body, compilation.GetSemanticModel(body.SyntaxTree), true);

        var other = compilation.References
            .OfType<CompilationReference>()
            .Select(reference => reference.Compilation)
            .FirstOrDefault(candidate => candidate.ContainsSyntaxTree(body.SyntaxTree));
        return other == null ? default : (body, other.GetSemanticModel(body.SyntaxTree), false);
    }

    private static ISymbol? Resolve(InvocationExpressionSyntax call, SemanticModel? semanticModel)
    {
        if (semanticModel == null) return null;
        var info = semanticModel.GetSymbolInfo(call);
        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }
}
