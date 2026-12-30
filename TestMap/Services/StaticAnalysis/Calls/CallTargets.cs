using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>What is known about the type of an object: the type itself, or only what it is declared as.</summary>
internal sealed record ObjectType(ITypeSymbol Type, bool IsExact);

/// <summary>The methods that a call through an interface or a virtual method can run.</summary>
internal static class CallTargets
{
    /// <summary>Whether the object decides which method runs, and not only the call.</summary>
    public static bool DependsOnObject(IMethodSymbol method)
    {
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation)) return false;
        if (method.ReducedFrom != null || (method.IsStatic && !method.IsAbstract)) return false;
        if (method.ContainingType.TypeKind == TypeKind.Interface) return method.IsAbstract || method.IsVirtual;

        return (method.IsAbstract || method.IsVirtual || method.IsOverride) &&
               !method.IsSealed && !method.ContainingType.IsSealed;
    }

    /// <summary>
    /// The methods of the solution that can run. One means that the compiler knows it, several that any of them may be
    /// the one.
    /// </summary>
    /// <param name="called">The method that the call names.</param>
    /// <param name="objects">
    /// What is known about the object. Several when it depends on a condition, none for a mock, which runs nothing.
    /// </param>
    public static IReadOnlyList<IMethodSymbol> Of(
        IMethodSymbol called, IReadOnlyList<ObjectType> objects, KnownTypes types)
    {
        var targets = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);
        foreach (var known in objects.SelectMany(x => WithConstraints(x, called)))
        foreach (var method in Of(called, known.Type, known.IsExact, types))
            if (method is { IsAbstract: false } && SymbolIds.IsInSource(method))
                targets.TryAdd(SymbolIds.Of(method), method);

        return targets.Values.ToList();
    }

    private static IEnumerable<IMethodSymbol?> Of(
        IMethodSymbol called, INamedTypeSymbol type, bool isExact, KnownTypes types)
    {
        var own = type.TypeKind == TypeKind.Interface ? null : ImplementationIn(type, called);
        if (isExact || type.IsSealed || type.IsValueType) return [own];

        // Every object has ToString, and many have Dispose. Without the type of the object, all of them would fit.
        if (SymbolIds.IsDotNet(called) && (own == null || !SymbolIds.IsInSource(own))) return [];

        var found = types.Of(type).Select(x => ImplementationIn(x, called)).ToList();
        return found.Count > 0 ? found : [own ?? called];
    }

    private static IEnumerable<(INamedTypeSymbol Type, bool IsExact)> WithConstraints(
        ObjectType known, IMethodSymbol called)
    {
        if (known.Type is INamedTypeSymbol type) return [(type, known.IsExact)];
        if (known.Type is not ITypeParameterSymbol parameter) return [];

        // Of the constraints, the one that has the method.
        var constraint = parameter.ConstraintTypes
            .OfType<INamedTypeSymbol>()
            .FirstOrDefault(x => SymbolIds.BasesOf(x).Concat(x.AllInterfaces).Any(y =>
                SymbolIds.Same(y, called.ContainingType)));
        return [(constraint ?? called.ContainingType, false)];
    }

    /// <summary>The method that runs when the call is made on an object of exactly this type.</summary>
    public static IMethodSymbol? ImplementationIn(INamedTypeSymbol type, IMethodSymbol called)
    {
        if (called.ContainingType.TypeKind != TypeKind.Interface) return MostDerived(type, called);

        var seenAs = type.AllInterfaces.Where(x => SymbolIds.Same(x, called.ContainingType)).ToList();
        var contract = seenAs.FirstOrDefault(x => SymbolIds.Fits(x, called.ContainingType)) ?? seenAs.FirstOrDefault();
        var member = contract?.GetMembers(called.Name).FirstOrDefault(x => SymbolIds.Same(x, called));
        if (member == null) return null;

        return type.FindImplementationForInterfaceMember(member) switch
        {
            IMethodSymbol { ContainingType.TypeKind: TypeKind.Interface } inInterface => inInterface,
            IMethodSymbol method => MostDerived(type, method) ?? method,
            _ => null
        };
    }

    private static IMethodSymbol? MostDerived(INamedTypeSymbol type, IMethodSymbol method)
    {
        foreach (var current in SymbolIds.BasesOf(type))
        foreach (var member in current.GetMembers(method.Name).OfType<IMethodSymbol>())
            for (var overridden = member; overridden != null; overridden = overridden.OverriddenMethod)
                if (SymbolIds.Same(overridden, method))
                    return member;

        return null;
    }
}
