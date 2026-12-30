using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>
/// Compares symbols by the compiler's ids. Each project of a solution has its own compilation, so the same type can be
/// two different symbols.
/// </summary>
internal static class SymbolIds
{
    public static string Of(ISymbol symbol)
    {
        return symbol.OriginalDefinition.GetDocumentationCommentId() ??
               symbol.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    public static bool Same(ISymbol left, ISymbol right)
    {
        return SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition) ||
               Of(left) == Of(right);
    }

    public static bool IsInSource(ISymbol symbol)
    {
        return symbol.Locations.Any(location => location.IsInSource);
    }

    /// <summary>A part of .NET itself, like <c>IDisposable</c>. Almost every object has its methods.</summary>
    public static bool IsDotNet(ISymbol symbol)
    {
        return !IsInSource(symbol) && RootNamespaceOf(symbol) is "System" or "Microsoft";
    }

    public static string RootNamespaceOf(ISymbol symbol)
    {
        var current = symbol.ContainingNamespace;
        while (current is { IsGlobalNamespace: false, ContainingNamespace.IsGlobalNamespace: false })
            current = current.ContainingNamespace;
        return current?.Name ?? string.Empty;
    }

    /// <summary>
    /// Whether an object seen as the one type can be meant by the other: <c>IHandler&lt;Order&gt;</c> isn't
    /// <c>IHandler&lt;Invoice&gt;</c>. A type parameter that nothing is known about fits every type.
    /// </summary>
    public static bool Fits(ITypeSymbol left, ITypeSymbol right)
    {
        if (left is ITypeParameterSymbol || right is ITypeParameterSymbol) return true;
        if (left is IArrayTypeSymbol leftArray && right is IArrayTypeSymbol rightArray)
            return Fits(leftArray.ElementType, rightArray.ElementType);
        if (!Same(left, right)) return false;
        if (left is not INamedTypeSymbol leftType || right is not INamedTypeSymbol rightType) return true;

        for (var index = 0; index < leftType.TypeArguments.Length; index++)
        {
            var (a, b) = (leftType.TypeArguments[index], rightType.TypeArguments[index]);
            if (Fits(a, b)) continue;
            if (leftType.TypeParameters[index].Variance == VarianceKind.None || (!IsA(a, b) && !IsA(b, a))) return false;
        }

        return true;
    }

    public static ImmutableArray<INamedTypeSymbol> BasesOf(ITypeSymbol type)
    {
        var bases = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        for (var current = type as INamedTypeSymbol ?? type.BaseType; current != null; current = current.BaseType)
            bases.Add(current);
        return bases.ToImmutable();
    }

    private static bool IsA(ITypeSymbol type, ITypeSymbol other)
    {
        return BasesOf(type).Concat(type.AllInterfaces).Any(x => Same(x, other));
    }
}
