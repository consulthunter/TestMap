using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>What is known while code of a test is read: which object it runs on, and what the caller passed.</summary>
/// <param name="This">The type of the object that the code runs on, when it is known exactly.</param>
internal sealed record CallerState(
    INamedTypeSymbol? This,
    ImmutableDictionary<string, ITypeSymbol> TypeArguments,
    ImmutableDictionary<string, IReadOnlyList<ObjectType>> Arguments)
{
    public static readonly CallerState Unknown = new(
        null,
        ImmutableDictionary<string, ITypeSymbol>.Empty,
        ImmutableDictionary<string, IReadOnlyList<ObjectType>>.Empty);

    /// <summary>For code of the object itself, such as a test in its class.</summary>
    public static CallerState On(INamedTypeSymbol type)
    {
        return Unknown.WithTypeArgumentsOf(type) with { This = type };
    }

    public CallerState WithTypeArgumentsOf(INamedTypeSymbol type)
    {
        var known = TypeArguments;
        foreach (var current in SymbolIds.BasesOf(type))
            for (var index = 0; index < current.TypeParameters.Length; index++)
                if (current.TypeArguments[index] is not ITypeParameterSymbol)
                    known = known.SetItem(KeyOf(current.TypeParameters[index]), Resolve(current.TypeArguments[index]));
        return this with { TypeArguments = known };
    }

    /// <summary>The type with what the caller filled in for <c>T</c>.</summary>
    public ITypeSymbol Resolve(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol parameter)
            return TypeArguments.TryGetValue(KeyOf(parameter), out var known) ? known : type;
        if (type is not INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } named ||
            named.ContainingType is { IsGenericType: true } || named.TypeArguments.Length == 0)
            return type;

        var arguments = named.TypeArguments.Select(Resolve).ToArray();
        return arguments.SequenceEqual(named.TypeArguments, SymbolEqualityComparer.Default)
            ? type
            : named.OriginalDefinition.Construct(arguments);
    }

    public static string KeyOf(ITypeParameterSymbol parameter)
    {
        return $"{SymbolIds.Of(parameter.ContainingSymbol)}#{parameter.Ordinal}";
    }

    public static string KeyOf(IParameterSymbol parameter)
    {
        return $"{SymbolIds.Of(parameter.ContainingSymbol)}#{parameter.Ordinal}";
    }
}
