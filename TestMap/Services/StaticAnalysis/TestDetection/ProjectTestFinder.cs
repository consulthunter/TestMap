using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Rules;

namespace TestMap.Services.StaticAnalysis.TestDetection;

/// <summary>Looks into the code of a project for what tells whether it holds tests.</summary>
internal static class ProjectTestFinder
{
    /// <summary>
    /// The frameworks whose assemblies the project gets, also through other projects and packages. Empty when the
    /// packages didn't load.
    /// </summary>
    public static IReadOnlyList<string> FindFrameworks(Project project)
    {
        return project.MetadataReferences
            .OfType<PortableExecutableReference>()
            .Select(x => TestFramework.FromAssembly(Path.GetFileNameWithoutExtension(x.FilePath) ?? string.Empty))
            .OfType<TestFramework>()
            .Select(x => x.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The first test in a class that isn't abstract, such as <c>ParserTests.ReadsAnEmptyFile</c>. A test that a class gets
    /// from its base class counts too, also when that one is in another project.
    /// </summary>
    public static async Task<string?> FindTestAsync(
        Project project, IReadOnlyCollection<string> frameworks, CancellationToken cancellationToken = default)
    {
        if (await project.GetCompilationAsync(cancellationToken) is not { } compilation) return null;

        foreach (var document in project.Documents)
        {
            if (!CSharpAnalysisRules.ShouldAnalyzeDocument(document.FilePath) ||
                await document.GetSyntaxRootAsync(cancellationToken) is not { } root) continue;

            var model = compilation.GetSemanticModel(root.SyntaxTree);
            foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                if (model.GetDeclaredSymbol(declaration, cancellationToken) is INamedTypeSymbol { TypeKind: TypeKind.Class } type &&
                    (type.IsStatic || !type.IsAbstract) &&
                    FindTest(type, frameworks) is { } test)
                    return $"{type.Name}.{test.Name}";
        }

        return null;
    }

    private static ISymbol? FindTest(INamedTypeSymbol type, IReadOnlyCollection<string> frameworks)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.GetMembers().FirstOrDefault(x =>
                    x is IMethodSymbol { MethodKind: MethodKind.Ordinary } && TestRules.Detect(x, frameworks).IsTest) is { } test)
                return test;
        return null;
    }
}
