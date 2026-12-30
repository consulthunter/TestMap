using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.StaticAnalysis.Calls;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.Services.StaticAnalysis;

public sealed class RoslynSourceTestTraceService : IRoslynSourceTestTraceService
{
    /// <summary>Raise it when a change of the code finds other links. Links of two versions don't compare.</summary>
    public const string ResolverVersion = "roslyn-source-test-trace-v2";

    private readonly ProjectContext _context;
    private readonly TestMapDbContext _dbContext;
    private readonly IStaticAnalysisWorkspace _workspace;

    public RoslynSourceTestTraceService(
        ProjectContext context,
        TestMapDbContext dbContext,
        IStaticAnalysisWorkspace workspace)
    {
        _context = context;
        _dbContext = dbContext;
        _workspace = workspace;
    }

    public async Task<List<SourceTestMappingEntity>?> TraceAsync(
        int solutionId,
        IReadOnlySet<int> indexMemberIds,
        IReadOnlySet<int> testMemberIds,
        CancellationToken cancellationToken = default)
    {
        var solutionEntity = await _dbContext.CSharpSolutions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == solutionId, cancellationToken);
        if (solutionEntity == null || string.IsNullOrWhiteSpace(solutionEntity.FilePath)) return null;

        // Member rows are versioned and never removed, so the solution holds every version an
        // attempt ever produced. Only the ids the analysis pass observed describe the code on
        // disk; resolving against anything else can bind a call to another attempt's version.
        var memberRows = (await LoadMemberRowsAsync(solutionId, cancellationToken))
            .Where(x => indexMemberIds.Contains(x.MemberId))
            .ToList();
        var testMembers = memberRows
            .Where(x => x.IsTestMember && x.Kind == "method" && testMemberIds.Contains(x.MemberId))
            .OrderBy(x => x.MemberId)
            .ToList();
        if (testMembers.Count == 0) return [];

        var index = new RoslynMemberSymbolIndex(memberRows);
        var solution = await _workspace.OpenSolutionAsync(solutionEntity.FilePath, cancellationToken);
        var solutionTypes = new SolutionTypes(solution, RoslynAnalysisUtilities.IsLikelyTestPath);
        var config = _context.Project.Config.TestingConfig.GenerationConfig.TargetSelection;
        var traces = new Dictionary<ProjectId, Trace>();
        async Task<Trace> TraceInAsync(Project project)
        {
            if (!traces.TryGetValue(project.Id, out var trace))
                traces[project.Id] = trace = new Trace(
                    solution,
                    index,
                    await solutionTypes.ForAsync(project, false, cancellationToken),
                    config.MaxTestCodeDepth,
                    cancellationToken);
            return trace;
        }

        var setups = new Dictionary<INamedTypeSymbol, IReadOnlyList<Link>>(SymbolEqualityComparer.Default);
        var runners = new Dictionary<INamedTypeSymbol, IReadOnlyList<(INamedTypeSymbol, Project)>>(
            SymbolEqualityComparer.Default);

        var mappings = new List<SourceTestMappingEntity>();
        foreach (var testMember in testMembers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = RoslynAnalysisUtilities.FindDocumentByPath(solution, testMember.FilePath);
            if (document == null) continue;

            var root = await document.GetSyntaxRootAsync(cancellationToken);
            var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
            if (root == null || semanticModel == null) continue;

            var declaration = RoslynAnalysisUtilities.FindMemberDeclaration(root, testMember);
            if (declaration == null ||
                semanticModel.GetDeclaredSymbol(declaration, cancellationToken)?.ContainingType is not { } testType)
                continue;

            if (!runners.TryGetValue(testType, out var testRunners))
                runners[testType] = testRunners =
                    await solutionTypes.RunnersOfAsync(testType, document.Project, cancellationToken);

            var links = new List<Link>();
            // A test in a base class runs once for each class that derives from it, with other types for T.
            foreach (var (runner, project) in testRunners)
            {
                var trace = await TraceInAsync(project);
                links.AddRange(trace.From(declaration, semanticModel, CallerState.On(runner)));

                if (!setups.TryGetValue(runner, out var setup)) setups[runner] = setup = trace.FromSetupOf(runner);
                links.AddRange(setup);
            }

            if (testRunners.Count == 0)
                links.AddRange((await TraceInAsync(document.Project))
                    .From(declaration, semanticModel, CallerState.Unknown));

            // One link for each method, and that the best one.
            mappings.AddRange(links
                .Where(x => !x.Path.Contains(testMember.MemberId))
                .GroupBy(x => x.Path[^1])
                .Select(x => x.OrderBy(link => link.Kind).ThenBy(link => link.Path.Length).First())
                .Select(x => CreateMapping(testMember.MemberId, x, index)));
        }

        return mappings;
    }

    private Task<List<RoslynMemberSymbolRow>> LoadMemberRowsAsync(
        int solutionId,
        CancellationToken cancellationToken)
    {
        return RoslynMemberSymbolIndex.LoadRowsAsync(_dbContext, solutionId, cancellationToken);
    }

    private static SourceTestMappingEntity CreateMapping(int testMemberId, Link link, RoslynMemberSymbolIndex index)
    {
        var path = link.Path.Prepend(testMemberId).ToList();
        return new SourceTestMappingEntity
        {
            SourceMemberId = path[^1],
            TestMemberId = testMemberId,
            LinkKind = link.Kind,
            AccessPathStrategy = ResolveAccessPathStrategy(path, index),
            PathLength = path.Count - 1,
            Summary = $"{link.Kind}: {string.Join(" -> ", path.Select(id => $"{index[id].Name}({id})"))}.",
            ResolverVersion = ResolverVersion,
            CreatedAt = DateTime.UtcNow,
            TraceSteps = BuildTraceSteps(path)
        };
    }

    private static List<SourceTestMappingTraceStepEntity> BuildTraceSteps(IReadOnlyList<int> path)
    {
        var steps = new List<SourceTestMappingTraceStepEntity>();
        for (var index = 0; index < path.Count - 1; index++)
            steps.Add(new SourceTestMappingTraceStepEntity
            {
                StepIndex = index,
                FromMemberId = path[index],
                ToMemberId = path[index + 1]
            });

        return steps;
    }

    /// <summary>A link stops at the first method of production code, so what is in between is code of the tests.</summary>
    internal static string ResolveAccessPathStrategy(IReadOnlyList<int> path, RoslynMemberSymbolIndex index)
    {
        if (path.Count > 2) return TestAccessStrategy.HelperMediatedPath.ToString();

        var target = index[path[^1]];
        return MemberVisibilityResolver.Resolve(target.Modifiers, target.FullString, target.ObjectKind) switch
        {
            MemberVisibility.Public => TestAccessStrategy.DirectPublicCall.ToString(),
            MemberVisibility.Internal => TestAccessStrategy.DirectInternalCall.ToString(),
            MemberVisibility.Protected => TestAccessStrategy.ProtectedSubclassHarness.ToString(),
            _ => TestAccessStrategy.NotReasonablyTestable.ToString()
        };
    }

    /// <param name="Path">The members from the first that the test calls to the method of production code.</param>
    private sealed record Link(ImmutableArray<int> Path, bool IsPossible)
    {
        public LinkKind Kind => IsPossible ? LinkKind.Possible : Path.Length == 1 ? LinkKind.Direct : LinkKind.Helper;
    }

    /// <summary>Follows the calls of one test, through code of the tests, up to production code.</summary>
    private sealed class Trace(
        Solution solution,
        RoslynMemberSymbolIndex index,
        KnownTypes types,
        int maxDepth,
        CancellationToken cancellationToken)
    {
        private readonly ObjectKnowledge _objects = new(tree => ModelOf(solution, tree, cancellationToken));

        public IReadOnlyList<Link> From(SyntaxNode code, SemanticModel model, CallerState caller)
        {
            var links = new List<Link>();
            Follow(code, model, caller, new Link([], false), links);
            return links;
        }

        public IReadOnlyList<Link> FromSetupOf(INamedTypeSymbol runner)
        {
            var links = new List<Link>();
            if (maxDepth < 1) return links;

            foreach (var (member, code, on) in TestFixtures.Of(runner, types))
                if (index.TryResolve(member) is { IsTestSupport: true } row &&
                    ModelOf(solution, code.SyntaxTree, cancellationToken) is { } model)
                    Follow(code, model, CallerState.On(on), new Link([row.MemberId], false), links);
            return links;
        }

        private void Follow(SyntaxNode code, SemanticModel model, CallerState caller, Link path, List<Link> links)
        {
            foreach (var call in CallSites.In(code))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var called = CallSites.MethodOf(call, model) ?? ConstructorOf(call, model, caller);
                if (called == null || IsAssertion(call, called)) continue;

                IReadOnlyList<ObjectType> objects = [];
                IReadOnlyList<IMethodSymbol> targets = [called];
                if (!called.IsStatic && called.MethodKind == MethodKind.Ordinary)
                {
                    // Also for a method that no type can replace: a helper method can call one that is.
                    var isReplaceable = CallTargets.DependsOnObject(called) &&
                                        CallSites.ReceiverOf(call) is not BaseExpressionSyntax;
                    if (isReplaceable || index.TryResolve(called) is { IsProduction: false })
                        objects = _objects.ObjectOf(call, called, model, caller);
                    if (isReplaceable) targets = CallTargets.Of(called, objects, types);
                }
                else if (CallTargets.DependsOnObject(called))
                {
                    objects = _objects.ObjectOf(call, called, model, caller);
                    targets = CallTargets.Of(called, objects, types);
                }

                foreach (var target in targets)
                {
                    if (index.TryResolve(target) is not { } row)
                    {
                        // A class without a constructor of its own has no row for it, but its fields can call something.
                        if (target.MethodKind == MethodKind.Constructor && path.Path.Length < maxDepth)
                            FollowStartValues(call, called, target, objects, model, caller, path, links);
                        continue;
                    }

                    if (path.Path.Contains(row.MemberId)) continue;

                    var next = new Link(path.Path.Add(row.MemberId), path.IsPossible || targets.Count > 1);
                    // Stop at the first production member. A link says what the test calls, not what that method
                    // calls in turn.
                    if (row.IsProduction)
                        links.Add(next);
                    else if (row.IsTestSupport && next.Path.Length <= maxDepth)
                        FollowInto(call, called, target, objects, model, caller, next, links);
                }
            }

            if (path.Path.Length < maxDepth) FollowStaticValues(code, model, caller, path, links);
        }

        /// <summary>A test that reads a static field of the tests uses what created its value.</summary>
        private void FollowStaticValues(
            SyntaxNode code, SemanticModel model, CallerState caller, Link path, List<Link> links)
        {
            foreach (var member in CallSites.StaticValuesIn(code, model))
                if (SymbolIds.IsInSource(member) && TestFixtures.StartValueOf(member) is { } value &&
                    index.TryResolve(member) is { IsTestSupport: true } row && !path.Path.Contains(row.MemberId) &&
                    ModelOf(solution, value.SyntaxTree, cancellationToken) is { } valueModel)
                    Follow(value, valueModel,
                        caller.Resolve(member.ContainingType) is INamedTypeSymbol type
                            ? CallerState.Unknown.WithTypeArgumentsOf(type)
                            : CallerState.Unknown,
                        path with { Path = path.Path.Add(row.MemberId) }, links);
        }

        private void FollowInto(
            SyntaxNode call,
            IMethodSymbol called,
            IMethodSymbol target,
            IReadOnlyList<ObjectType> objects,
            SemanticModel model,
            CallerState caller,
            Link path,
            List<Link> links)
        {
            if (target.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is
                    BaseMethodDeclarationSyntax code && ModelOf(solution, code.SyntaxTree, cancellationToken) is { } codeModel)
                Follow(code, codeModel, _objects.Enter(call, called, target, objects, model, caller), path, links);

            if (target.MethodKind == MethodKind.Constructor && path.Path.Length < maxDepth)
                FollowStartValues(call, called, target, objects, model, caller, path, links);
        }

        private void FollowStartValues(
            SyntaxNode call,
            IMethodSymbol called,
            IMethodSymbol constructor,
            IReadOnlyList<ObjectType> objects,
            SemanticModel model,
            CallerState caller,
            Link path,
            List<Link> links)
        {
            if (!SymbolIds.IsInSource(constructor.ContainingType)) return;

            foreach (var (member, value) in TestFixtures.StartValuesOf(constructor.ContainingType))
                if (index.TryResolve(member) is { IsTestSupport: true } row && !path.Path.Contains(row.MemberId) &&
                    ModelOf(solution, value.SyntaxTree, cancellationToken) is { } valueModel)
                    Follow(value, valueModel, _objects.Enter(call, called, constructor, objects, model, caller),
                        path with { Path = path.Path.Add(row.MemberId) }, links);
        }

        /// <summary><c>new T()</c> names no constructor.</summary>
        private static IMethodSymbol? ConstructorOf(SyntaxNode call, SemanticModel model, CallerState caller)
        {
            return call is ObjectCreationExpressionSyntax creation &&
                   model.GetTypeInfo(creation).Type is ITypeParameterSymbol parameter &&
                   caller.Resolve(parameter) is INamedTypeSymbol type
                ? type.InstanceConstructors.FirstOrDefault(x => x.Parameters.Length == 0)
                : null;
        }

        private static bool IsAssertion(SyntaxNode call, IMethodSymbol called)
        {
            return call is InvocationExpressionSyntax invocation &&
                   RoslynAnalysisUtilities.NormalizeSymbol(called) is { } symbol &&
                   AssertionPatternCatalog.Shared.Match(invocation, symbol) != null;
        }
    }

    private static SemanticModel? ModelOf(Solution solution, SyntaxTree tree, CancellationToken cancellationToken)
    {
        return solution.GetDocument(tree)?.GetSemanticModelAsync(cancellationToken).GetAwaiter().GetResult();
    }
}
