using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>The classes and structs that a solution declares, for each project. Read once and kept.</summary>
/// <param name="isTestProject">Whether the project at a path has tests.</param>
internal sealed class SolutionTypes(Solution solution, Func<string, bool> isTestProject)
{
    private readonly Dictionary<ProjectId, IReadOnlyList<INamedTypeSymbol>> _declared = [];
    private readonly Dictionary<(ProjectId, bool), KnownTypes> _known = [];

    /// <summary>
    /// The types that an object in this project can have: those of the project and of all projects it refers to.
    /// For production code also those of the other production projects, where an interface is often implemented. The
    /// fakes of a test project aren't among them.
    /// </summary>
    public async Task<KnownTypes> ForAsync(Project project, bool isProduction, CancellationToken cancellationToken)
    {
        if (_known.TryGetValue((project.Id, isProduction), out var known)) return known;

        var visible = solution.GetProjectDependencyGraph()
            .GetProjectsThatThisProjectTransitivelyDependsOn(project.Id)
            .Prepend(project.Id)
            .ToList();
        // A project for several versions of .NET is there several times. The version that is referred to counts.
        var paths = visible.Select(PathOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (isProduction)
            visible.AddRange(solution.Projects
                .Where(x => x.FilePath != null && !isTestProject(x.FilePath) && paths.Add(x.FilePath))
                .Select(x => x.Id));

        var types = new List<INamedTypeSymbol>();
        foreach (var id in visible) types.AddRange(await DeclaredInAsync(id, cancellationToken));
        return _known[(project.Id, isProduction)] = new KnownTypes(types);
    }

    /// <summary>The types that run the tests of a type: itself and all that derive from it, with their projects.</summary>
    public async Task<IReadOnlyList<(INamedTypeSymbol Type, Project Project)>> RunnersOfAsync(
        INamedTypeSymbol testType, Project project, CancellationToken cancellationToken)
    {
        var runners = new List<(INamedTypeSymbol, Project)>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = solution.GetProjectDependencyGraph()
            .GetProjectsThatTransitivelyDependOnThisProject(project.Id)
            .Prepend(project.Id);
        foreach (var id in candidates)
        {
            if (!paths.Add(PathOf(id))) continue;
            foreach (var type in await DeclaredInAsync(id, cancellationToken))
                if (!type.IsAbstract && SymbolIds.BasesOf(type).Any(x => SymbolIds.Same(x, testType)))
                    runners.AddRange(Closed(type).Select(x => (x, solution.GetProject(id)!)));
        }

        return runners;
    }

    /// <summary>NUnit names the types for a generic class of tests in an attribute.</summary>
    private static IEnumerable<INamedTypeSymbol> Closed(INamedTypeSymbol type)
    {
        if (type.TypeParameters.Length == 0) return [type];

        var closed = type.GetAttributes()
            .Where(x => x.AttributeClass?.Name == "TestFixtureAttribute")
            .Select(x => x.ConstructorArguments
                .SelectMany(y => y.Kind == TypedConstantKind.Array ? y.Values : [y])
                .Select(y => y.Value)
                .OfType<ITypeSymbol>()
                .ToArray())
            .Where(x => x.Length == type.TypeParameters.Length)
            .Select(x => type.Construct(x))
            .ToList();
        return closed.Count > 0 ? closed : [type];
    }

    private string PathOf(ProjectId id)
    {
        return solution.GetProject(id)?.FilePath ?? id.ToString();
    }

    private async Task<IReadOnlyList<INamedTypeSymbol>> DeclaredInAsync(ProjectId id, CancellationToken cancellationToken)
    {
        if (_declared.TryGetValue(id, out var types)) return types;

        var compilation = await solution.GetProject(id)!.GetCompilationAsync(cancellationToken);
        return _declared[id] = compilation == null ? [] : TypesIn(compilation.Assembly.GlobalNamespace).ToList();
    }

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } type) yield return type;
            if (member is INamespaceOrTypeSymbol inner)
                foreach (var type2 in TypesIn(inner))
                    yield return type2;
        }
    }
}

/// <summary>Types that can be found by what they derive from or implement.</summary>
internal sealed class KnownTypes
{
    private readonly Dictionary<string, List<(INamedTypeSymbol Type, INamedTypeSymbol SeenAs)>> _bySuperType =
        new(StringComparer.Ordinal);

    public IReadOnlyList<INamedTypeSymbol> All { get; }

    public KnownTypes(IReadOnlyList<INamedTypeSymbol> types)
    {
        All = types;
        foreach (var type in types.Where(x => !x.IsAbstract && !x.IsStatic))
        foreach (var seenAs in SymbolIds.BasesOf(type).Concat(type.AllInterfaces))
        {
            // Every type is an object, so that says nothing.
            if (seenAs.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType) continue;

            var key = SymbolIds.Of(seenAs);
            if (!_bySuperType.TryGetValue(key, out var known)) _bySuperType[key] = known = [];
            known.Add((type, seenAs));
        }
    }

    /// <summary>All types whose objects can stand where the given type is declared.</summary>
    public IEnumerable<INamedTypeSymbol> Of(INamedTypeSymbol declared)
    {
        return _bySuperType.TryGetValue(SymbolIds.Of(declared), out var known)
            ? known.Where(x => SymbolIds.Fits(x.SeenAs, declared)).Select(x => x.Type)
            : [];
    }
}
