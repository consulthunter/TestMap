using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>The code that a test framework runs before a test: what the test's class and its fixtures set up.</summary>
internal static class TestFixtures
{
    private static readonly HashSet<string> SetupAttributes = new(StringComparer.Ordinal)
    {
        "SetUp", "OneTimeSetUp", "TestInitialize", "ClassInitialize", "Before"
    };

    /// <summary>
    /// For NUnit and MSTest the setup methods, for xUnit the constructor, <c>InitializeAsync</c> and the classes of
    /// <c>IClassFixture</c> and <c>ICollectionFixture</c>, and for all of them what the fields of an object start with.
    /// </summary>
    /// <param name="runner">The class that runs the test.</param>
    /// <param name="types">Where the class that names the fixtures of a collection is searched.</param>
    /// <returns>Each member with its code, and the type of the object that it runs on.</returns>
    public static IEnumerable<(ISymbol Member, SyntaxNode Code, INamedTypeSymbol On)> Of(
        INamedTypeSymbol runner, KnownTypes types)
    {
        var fixtures = runner.AllInterfaces
            .Concat(CollectionOf(runner, types))
            .Where(x => x is { Name: "IClassFixture" or "ICollectionFixture", TypeArguments.Length: 1 })
            .Select(x => x.TypeArguments[0])
            .OfType<INamedTypeSymbol>();
        return fixtures.Append(runner).SelectMany(SetupOf);
    }

    /// <summary>
    /// What <c>new</c> runs besides the constructor. What a static field starts with runs once for the whole class, so
    /// it says nothing about a test that doesn't read the field.
    /// </summary>
    public static IEnumerable<(ISymbol Member, SyntaxNode Code)> StartValuesOf(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers().Where(x => !x.IsStatic))
            if (StartValueOf(member) is { } value)
                yield return (member, value);
    }

    /// <summary>What a field or property starts with, or null when nothing is written there.</summary>
    public static SyntaxNode? StartValueOf(ISymbol member)
    {
        return member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            VariableDeclaratorSyntax variable => variable.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value,
            _ => null
        };
    }

    private static IEnumerable<(ISymbol, SyntaxNode, INamedTypeSymbol)> SetupOf(INamedTypeSymbol type)
    {
        foreach (var current in SymbolIds.BasesOf(type).Reverse().Where(SymbolIds.IsInSource))
        {
            foreach (var (member, code) in StartValuesOf(current)) yield return (member, code, type);

            foreach (var method in current.GetMembers().OfType<IMethodSymbol>().Where(IsSetup))
                // The code of a primary constructor is the whole class.
                if (method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is BaseMethodDeclarationSyntax code)
                    yield return (method, code, type);
        }
    }

    private static bool IsSetup(IMethodSymbol method)
    {
        if (method.MethodKind == MethodKind.Constructor) return true;
        if (method.Name == "InitializeAsync" && method.ContainingType.AllInterfaces.Any(x => x.Name == "IAsyncLifetime"))
            return true;

        return method.GetAttributes().Any(x =>
        {
            for (var attribute = x.AttributeClass; attribute != null; attribute = attribute.BaseType)
                if (SetupAttributes.Contains(WithoutSuffix(attribute.Name)))
                    return true;
            return false;
        });
    }

    private static IEnumerable<INamedTypeSymbol> CollectionOf(INamedTypeSymbol runner, KnownTypes types)
    {
        var name = SymbolIds.BasesOf(runner)
            .SelectMany(x => x.GetAttributes())
            .FirstOrDefault(x => WithoutSuffix(x.AttributeClass?.Name) == "Collection");
        if (name == null) return [];
        if (name.AttributeClass is { TypeArguments: [INamedTypeSymbol definition] }) return definition.AllInterfaces;

        return name.ConstructorArguments.FirstOrDefault() switch
        {
            { Value: INamedTypeSymbol named } => named.AllInterfaces,
            { Value: string text } => types.All
                .Where(x => x.GetAttributes().Any(y =>
                    WithoutSuffix(y.AttributeClass?.Name) == "CollectionDefinition" &&
                    y.ConstructorArguments.FirstOrDefault().Value as string == text))
                .Take(1)
                .SelectMany(x => x.AllInterfaces),
            _ => []
        };
    }

    private static string WithoutSuffix(string? attribute)
    {
        return attribute?.EndsWith("Attribute", StringComparison.Ordinal) == true
            ? attribute[..^"Attribute".Length]
            : attribute ?? string.Empty;
    }
}
