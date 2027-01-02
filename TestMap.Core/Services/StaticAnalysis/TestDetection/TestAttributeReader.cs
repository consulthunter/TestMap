using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Code;

namespace TestMap.Services.StaticAnalysis.TestDetection;

/// <summary>Whether a member is a test, and of which framework. See <c>TestRules.Detect</c> for the decision.</summary>
/// <param name="IsTest">Also true when it is a test for certain and only its framework isn't known.</param>
/// <param name="Framework">Empty when it isn't known, or when this is no test.</param>
/// <param name="Source">One of <see cref="TestDetectionSource"/>. Empty when this is no test.</param>
/// <param name="Reason">What decided, in words. Empty when this is no test.</param>
internal sealed record DetectedTest(bool IsTest, string Framework, string Source, string Reason)
{
    public static DetectedTest None { get; } = new(false, string.Empty, string.Empty, string.Empty);
}

/// <summary>What the attributes of one member are, as the compiler sees them.</summary>
/// <param name="Known">The framework that the attribute's class leads to, or null.</param>
/// <param name="Path">For a known one: the class that leads to it, its assembly, and the attribute itself.</param>
/// <param name="MissingName">The name of the first class that the compiler couldn't find, or null.</param>
/// <param name="IsQualified">Whether <paramref name="MissingName"/> has its namespace.</param>
internal sealed record TestAttribute(TestFramework? Known, string Path, string? MissingName, bool IsQualified);

internal static class TestAttributeReader
{
    public static IEnumerable<TestAttribute> Read(ISymbol member)
    {
        return member.GetAttributes().Select(Read).OfType<TestAttribute>();
    }

    private static TestAttribute? Read(AttributeData attribute)
    {
        if (attribute.AttributeClass is not { } type) return null;
        // An attribute of the project whose own base class is missing: the compiler doesn't take it for an attribute, but
        // still says which class it is.
        if (type is IErrorTypeSymbol { CandidateSymbols: [INamedTypeSymbol { TypeKind: not TypeKind.Error } meant] })
            type = meant;
        var written = Shorten(type.Name);

        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            if (current.TypeKind == TypeKind.Error)
            {
                var name = NameOfMissing(attribute, current, SymbolEqualityComparer.Default.Equals(current, type));
                return new TestAttribute(null, written, name, name.Contains('.'));
            }

            if (TestFramework.FromAttributeType(FullNameOf(current)) is { } framework)
                return Known(framework, current, written);
        }

        foreach (var contract in type.AllInterfaces)
            if (TestFramework.FromAttributeType(FullNameOf(contract)) is { } framework)
                return Known(framework, contract, written);
        return null;
    }

    private static TestAttribute Known(TestFramework framework, INamedTypeSymbol type, string written)
    {
        var path = $"[{written}] is {FullNameOf(type)} from {type.ContainingAssembly?.Name}";
        return new TestAttribute(framework, path, null, false);
    }

    /// <summary>
    /// The compiler names a class that it can't find in more than one way, so for the attribute itself the text in the
    /// file is used. For a missing base class there is only the compiler's name.
    /// </summary>
    private static string NameOfMissing(AttributeData attribute, INamedTypeSymbol missing, bool isAttributeItself)
    {
        var name = isAttributeItself && attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax syntax
            ? syntax.Name.ToString()
            : missing.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        return Shorten(name.Replace("global::", string.Empty).Split('<')[0].Trim());
    }

    private static string FullNameOf(INamedTypeSymbol type)
    {
        return type.OriginalDefinition.ContainingNamespace is { IsGlobalNamespace: false } ns
            ? $"{ns.ToDisplayString()}.{type.Name}"
            : type.Name;
    }

    private static string Shorten(string name)
    {
        const string suffix = "Attribute";
        return name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length
            ? name[..^suffix.Length]
            : name;
    }
}
