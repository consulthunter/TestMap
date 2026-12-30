using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.StaticAnalysis.Calls;
using TestMap.Services.StaticAnalysis.TestDetection;

namespace TestMap.Services.StaticAnalysis;

using CodeLocation = Models.Code.Location;
using RoslynProject = Project;

public class AnalyzeProjectService : IAnalyzeProjectService
{
    private readonly ProjectContext _context;
    private readonly ProjectStructureRepository _projectStructureRepository;
    private readonly FileRepository _fileRepository;
    private readonly ObjectRepository _objectRepository;
    private readonly MemberRepository _memberRepository;
    private readonly InvocationRepository _invocationRepository;
    private readonly IStaticAnalysisWorkspace _staticAnalysisWorkspace;
    private readonly SourceTestMappingRefreshService _sourceTestMappingRefreshService;
    private readonly AssertionPatternCatalog _assertions;
    private readonly AssertionStrengthAnalyzer _assertionStrengthAnalyzer;
    private readonly TestAssertionStrengthRepository _assertionStrengthRepository;
    private readonly List<OpenCall> _openCalls = [];
    private readonly HashSet<string> _savedProjects = new(StringComparer.OrdinalIgnoreCase);

    public AnalyzeProjectService(
        ProjectContext context,
        ProjectStructureRepository projectStructureRepository,
        FileRepository fileRepository,
        ObjectRepository objectRepository,
        MemberRepository memberRepository,
        InvocationRepository invocationRepository,
        IStaticAnalysisWorkspace staticAnalysisWorkspace,
        SourceTestMappingRefreshService sourceTestMappingRefreshService,
        TestAssertionStrengthRepository assertionStrengthRepository)
    {
        _context = context;
        _projectStructureRepository = projectStructureRepository;
        _fileRepository = fileRepository;
        _objectRepository = objectRepository;
        _memberRepository = memberRepository;
        _invocationRepository = invocationRepository;
        _staticAnalysisWorkspace = staticAnalysisWorkspace;
        _sourceTestMappingRefreshService = sourceTestMappingRefreshService;
        _assertions = AssertionPatternCatalog.ForProject(context.Project);
        _assertionStrengthAnalyzer = new AssertionStrengthAnalyzer(_assertions);
        _assertionStrengthRepository = assertionStrengthRepository;
    }

    public async Task AnalyzeProjectAsync(
        CSharpProjectModel analysisProject,
        Dictionary<string, int>? sharedMemberIds = null,
        MemberAnalysisOrigin? origin = null)
    {
        sharedMemberIds ??= new Dictionary<string, int>(StringComparer.Ordinal);
        origin ??= MemberAnalysisOrigin.Baseline();

        await EnsureProjectPersistedAsync(analysisProject);

        var project = await _staticAnalysisWorkspace.RefreshProjectAsync(analysisProject.FilePath);
        project = RemoveSourceGenerators(project);

        var compilation = await project.GetCompilationAsync();
        if (compilation == null)
        {
            _context.Logger?.Warning("Compilation could not be created for {ProjectFilePath}",
                analysisProject.FilePath);
            return;
        }

        analysisProject.DocumentFilePaths = project.Documents
            .Select(x => x.FilePath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var projectDocumentPaths = new HashSet<string>(
            analysisProject.DocumentFilePaths,
            StringComparer.OrdinalIgnoreCase);

        var state = new AnalysisState(
            projectDocumentPaths,
            sharedMemberIds,
            analysisProject.BuildMetadata.TestFrameworks,
            analysisProject.FilePath,
            analysisProject.BuildMetadata.IsTestCode || RoslynAnalysisUtilities.IsLikelyTestPath(analysisProject.FilePath),
            tree => project.Solution.GetDocument(tree)?.GetSemanticModelAsync().GetAwaiter().GetResult());

        foreach (var document in project.Documents)
        {
            if (!CSharpAnalysisRules.ShouldAnalyzeDocument(document.FilePath)) continue;

            await AnalyzeDocumentAsync(document, compilation, analysisProject, state, origin);
        }

        await SaveCallsAsync(state, origin);
        if (state.TestsFoundByName > 0)
            _context.Logger?.Warning(
                "{Count} tests of {ProjectFilePath} were found by the names of their attributes, because the packages of the project didn't load.",
                state.TestsFoundByName,
                analysisProject.FilePath);
    }

    public async Task RefreshSourceTestMappingsAsync(
        IReadOnlyCollection<int> observedMemberIds,
        MemberAnalysisOrigin origin,
        CancellationToken cancellationToken = default)
    {
        await SaveOpenCallsAsync(origin, cancellationToken);

        var solutionIds = _context.Project.Solutions
            .Select(x => x.Id)
            .Where(x => x > 0)
            .Distinct()
            .ToList();
        await _sourceTestMappingRefreshService.RefreshAsync(
            solutionIds,
            observedMemberIds.ToHashSet(),
            origin,
            cancellationToken);
    }

    private static RoslynProject RemoveSourceGenerators(RoslynProject project)
    {
        var solution = project.Solution;
        foreach (var solutionProject in solution.Projects)
            if (solutionProject.AnalyzerReferences.Any())
                solution = solution.WithProjectAnalyzerReferences(
                    solutionProject.Id,
                    []);

        return solution.GetProject(project.Id) ?? project;
    }

    private async Task EnsureProjectPersistedAsync(CSharpProjectModel analysisProject)
    {
        if (!_context.Project.Solutions.Any(x => x.Projects.Contains(analysisProject.FilePath)))
            throw new InvalidOperationException($"No solution mapping was found for {analysisProject.FilePath}.");

        // All of them at once, because a project can refer to one that is analyzed later.
        if (_savedProjects.Contains(analysisProject.FilePath)) return;
        var projects = _context.Project.Projects.Union([analysisProject]).ToList();
        await _projectStructureRepository.SaveAsync(_context.Project.Solutions, projects);
        _savedProjects.UnionWith(projects.Select(x => x.FilePath));
    }

    private async Task AnalyzeDocumentAsync(
        Document document,
        Compilation compilation,
        CSharpProjectModel analysisProject,
        AnalysisState state,
        MemberAnalysisOrigin origin)
    {
        var root = await document.GetSyntaxRootAsync();
        if (root == null || document.FilePath == null) return;

        var syntaxTree = root.SyntaxTree;
        var semanticModel = compilation.GetSemanticModel(syntaxTree);

        var fileId = await EnsureFilePersistedAsync(root, analysisProject.Id, document.FilePath, origin);
        var objectDeclarations = root.DescendantNodes()
            .OfType<BaseTypeDeclarationSyntax>()
            .Where(x => x.Parent is NamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax
                            or CompilationUnitSyntax
                        || x.Parent is TypeDeclarationSyntax or RecordDeclarationSyntax)
            .ToList();

        foreach (var objectDeclaration in objectDeclarations)
        {
            var objectSymbol = semanticModel.GetDeclaredSymbol(objectDeclaration) as INamedTypeSymbol;
            if (objectSymbol == null) continue;

            var objectKey = GetSymbolKey(objectSymbol);
            var members = GetMemberDeclarations(objectDeclaration)
                .SelectMany(declaration => CreateMembers(declaration, semanticModel, state.TestFrameworks, origin)
                    .Select(member => (Declaration: declaration, Member: member)))
                .ToList();

            // A partial type has one declaration per file. Each declaration gets the object row
            // of its own file (objects are identified by file), so its members keep a correct
            // file path; skipping later declarations dropped every member outside the first file.
            var declarationKey = $"{fileId}|{objectKey}";
            if (!state.DeclarationObjectIds.TryGetValue(declarationKey, out var objectId))
            {
                var objectModel = CreateObjectModel(
                    objectDeclaration, objectSymbol, fileId, members.Select(x => x.Member.Test).ToList(), origin);
                objectId = await _objectRepository.InsertOrUpdateAsync(objectModel);
                state.DeclarationObjectIds[declarationKey] = objectId;
            }

            foreach (var (memberDeclaration, pendingMember) in members)
            {
                if (state.MemberIds.ContainsKey(pendingMember.SymbolKey)) continue;

                pendingMember.Model.ObjectEntityId = objectId;
                if (pendingMember.Test.Source == TestDetectionSource.Name) state.TestsFoundByName++;
                var memberId = await _memberRepository.InsertOrUpdateAsync(pendingMember.Model);
                state.MemberIds[pendingMember.SymbolKey] = memberId;
                if (pendingMember.Model.IsTestMember)
                    await _assertionStrengthRepository.SaveForMemberAsync(
                        memberId,
                        _assertionStrengthAnalyzer.Analyze(memberDeclaration, semanticModel),
                        origin);

                CollectCalls(
                    pendingMember.SymbolKey,
                    memberDeclaration,
                    pendingMember.Model.IsTestMember,
                    semanticModel,
                    state);
            }
        }
    }

    private async Task<int> EnsureFilePersistedAsync(SyntaxNode root, int analysisProjectId, string filePath,
        MemberAnalysisOrigin origin)
    {
        var usingStatements = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Select(x => x.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var fileModel = new FileModel(usingStatements, analysisProjectId, filePath)
        {
            OriginKind = origin.Kind,
            OriginAttemptId = origin.AttemptId
        };
        return await _fileRepository.InsertOrUpdateAsync(fileModel);
    }

    private static IEnumerable<MemberDeclarationSyntax> GetMemberDeclarations(
        BaseTypeDeclarationSyntax objectDeclaration)
    {
        return objectDeclaration switch
        {
            TypeDeclarationSyntax typeDeclaration => typeDeclaration.Members.Where(IsSupportedMemberDeclaration),
            EnumDeclarationSyntax enumDeclaration => enumDeclaration.Members,
            _ => Enumerable.Empty<MemberDeclarationSyntax>()
        };
    }

    private static bool IsSupportedMemberDeclaration(MemberDeclarationSyntax declaration)
    {
        return declaration is MethodDeclarationSyntax
            or ConstructorDeclarationSyntax
            or DestructorDeclarationSyntax
            or PropertyDeclarationSyntax
            or IndexerDeclarationSyntax
            or FieldDeclarationSyntax
            or EventDeclarationSyntax
            or EventFieldDeclarationSyntax
            or OperatorDeclarationSyntax
            or ConversionOperatorDeclarationSyntax
            or EnumMemberDeclarationSyntax;
    }

    private static ObjectModel CreateObjectModel(
        BaseTypeDeclarationSyntax declaration,
        INamedTypeSymbol symbol,
        int fileId,
        IReadOnlyList<DetectedTest> tests,
        MemberAnalysisOrigin origin)
    {
        return new ObjectModel(
            GetAttributeStrings(declaration.AttributeLists),
            GetModifierStrings(declaration.Modifiers),
            CreateLocation(declaration),
            fileId: fileId,
            @namespace: RoslynAnalysisUtilities.ResolveNamespace(symbol),
            name: symbol.Name,
            kind: CSharpAnalysisRules.GetObjectKind(symbol),
            fullString: declaration.ToFullString().Trim(),
            isTestObject: tests.Any(x => x.IsTest),
            testFramework: TestRules.FrameworkOfClass(tests),
            signature: GetSymbolKey(symbol))
        {
            OriginKind = origin.Kind,
            OriginAttemptId = origin.AttemptId
        };
    }

    private static IEnumerable<PendingMember> CreateMembers(
        MemberDeclarationSyntax declaration,
        SemanticModel semanticModel,
        IReadOnlyCollection<string> testFrameworks,
        MemberAnalysisOrigin origin)
    {
        switch (declaration)
        {
            case FieldDeclarationSyntax fieldDeclaration:
            {
                foreach (var variable in fieldDeclaration.Declaration.Variables)
                {
                    var symbol = semanticModel.GetDeclaredSymbol(variable) as IFieldSymbol;
                    if (symbol == null) continue;

                    yield return CreateMember(
                        fieldDeclaration, symbol, variable.Identifier.Text, "field", testFrameworks, origin);
                }

                yield break;
            }
            case EventFieldDeclarationSyntax eventFieldDeclaration:
            {
                foreach (var variable in eventFieldDeclaration.Declaration.Variables)
                {
                    var symbol = semanticModel.GetDeclaredSymbol(variable) as IEventSymbol;
                    if (symbol == null) continue;

                    yield return CreateMember(
                        eventFieldDeclaration, symbol, variable.Identifier.Text, "event", testFrameworks, origin);
                }

                yield break;
            }
            default:
            {
                var symbol = semanticModel.GetDeclaredSymbol(declaration);
                if (symbol is not ISymbol memberSymbol) yield break;

                yield return CreateMember(
                    declaration, memberSymbol, memberSymbol.Name, CSharpAnalysisRules.GetMemberKind(memberSymbol),
                    testFrameworks, origin);
                yield break;
            }
        }
    }

    private static PendingMember CreateMember(
        MemberDeclarationSyntax declaration,
        ISymbol symbol,
        string name,
        string kind,
        IReadOnlyCollection<string> testFrameworks,
        MemberAnalysisOrigin origin)
    {
        var test = TestRules.Detect(symbol, testFrameworks);
        var model = new MemberModel(
            GetAttributeStrings(declaration.AttributeLists),
            GetModifierStrings(GetModifiers(declaration)),
            CreateLocation(declaration),
            name: name,
            kind: kind,
            fullString: declaration.ToFullString().Trim(),
            isTestMember: test.IsTest,
            isGenerated: false,
            // Member identity key. FullyQualifiedFormat omits parameters, so same-name overloads
            // shared one key and overwrote each other's row; the documentation id names the
            // parameter types (and ref/out), so each overload keeps its own row.
            signature: GetSymbolKey(symbol),
            originKind: origin.Kind,
            originAttemptId: origin.AttemptId)
        {
            TestFramework = test.Framework,
            TestDetection = test.Source,
            TestDetectionReason = test.Reason
        };
        return new PendingMember(GetSymbolKey(symbol), symbol, model, test);
    }

    /// <summary>
    /// The calls in a member, also those of production code: the way from a test to a method can lead through others.
    /// </summary>
    private void CollectCalls(
        string memberKey,
        MemberDeclarationSyntax declaration,
        bool isTestMember,
        SemanticModel semanticModel,
        AnalysisState state)
    {
        foreach (var node in CallSites.In(declaration))
        {
            var called = CallSites.MethodOf(node, semanticModel);
            var symbol = RoslynAnalysisUtilities.NormalizeSymbol(called);
            if (isTestMember &&
                node is InvocationExpressionSyntax assertionInvocation &&
                (symbol == null || !state.IsProjectSymbol(symbol)) &&
                _assertions.Match(assertionInvocation, symbol) != null)
            {
                AddCall(null, LinkKind.Direct);
                continue;
            }

            if (called == null || symbol == null) continue;

            var isInSolution = SymbolIds.IsInSource(symbol);
            if (!CallTargets.DependsOnObject(called) || CallSites.ReceiverOf(node) is BaseExpressionSyntax)
            {
                // Also a method of another project of the solution, but none that has no source here.
                if (isInSolution) AddCall(GetSymbolKey(symbol), LinkKind.Direct);
                continue;
            }

            // The method that the call names is a target of its own when it has no code. Which others can run is known
            // when all projects are read.
            if (isInSolution && called.IsAbstract) AddCall(GetSymbolKey(symbol), LinkKind.Direct);
            var objects = state.Objects.ObjectOf(node, called, semanticModel, CallerState.Unknown);
            if (objects.Count == 0) continue;
            if (!isInSolution && SymbolIds.IsDotNet(called) &&
                !objects.Any(x => x.Type is INamedTypeSymbol type && SymbolIds.IsInSource(type)))
                continue;

            state.OpenCalls.Add(new OpenCall(
                new PendingInvocation(
                    memberKey, GetSymbolKey(symbol), node.ToFullString().Trim(), CreateLocation(node), LinkKind.Direct),
                state.ProjectPath,
                state.IsTestProject,
                ReferenceTo(called.ContainingType),
                objects.Select(x => (ReferenceTo(x.Type), x.IsExact)).ToList(),
                state.MemberIds));

            void AddCall(string? targetKey, LinkKind kind)
            {
                state.Invocations.Add(new PendingInvocation(
                    memberKey, targetKey, node.ToFullString().Trim(), CreateLocation(node), kind));
            }
        }
    }

    private Task SaveCallsAsync(AnalysisState state, MemberAnalysisOrigin origin)
    {
        _openCalls.AddRange(state.OpenCalls);
        return SaveCallsAsync(state.Invocations, state.MemberIds, origin);
    }

    private async Task SaveCallsAsync(
        IEnumerable<PendingInvocation> calls, IReadOnlyDictionary<string, int> memberIds, MemberAnalysisOrigin origin)
    {
        var invocations = new List<InvocationModel>();
        foreach (var invocation in calls)
        {
            if (!memberIds.TryGetValue(invocation.SourceKey, out var memberId)) continue;

            int? invokedMemberId = null;
            if (invocation.TargetKey != null &&
                memberIds.TryGetValue(invocation.TargetKey, out var resolvedMemberId))
                invokedMemberId = resolvedMemberId;

            invocations.Add(new InvocationModel(
                invocation.Location,
                memberId: memberId,
                invokedMemberId: invokedMemberId,
                fullString: invocation.FullString,
                linkKind: invocation.Kind));
        }

        await _invocationRepository.SaveAllAsync(invocations, origin);
    }

    /// <summary>
    /// Saves which methods the calls through interfaces and virtual methods can run. A class can implement an
    /// interface of a project that was read before it, so this waits until all projects are read. The order of the
    /// projects, or a second analysis, then doesn't change what is found.
    /// </summary>
    private async Task SaveOpenCallsAsync(MemberAnalysisOrigin origin, CancellationToken cancellationToken)
    {
        var open = _openCalls.ToList();
        _openCalls.Clear();
        if (open.Count == 0) return;

        var paths = _context.Project.Projects
            .Where(x => x.BuildMetadata.IsTestCode)
            .Select(x => RoslynAnalysisUtilities.NormalizePath(x.FilePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsTestProject(string path) =>
            paths.Contains(RoslynAnalysisUtilities.NormalizePath(path)) || RoslynAnalysisUtilities.IsLikelyTestPath(path);

        var remaining = open.GroupBy(x => x.ProjectPath, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var solutionPath in _context.Project.Solutions.Select(x => x.FilePath).Distinct())
        {
            if (remaining.Count == 0) break;

            var solution = await _staticAnalysisWorkspace.OpenSolutionAsync(solutionPath, cancellationToken);
            var solutionTypes = new SolutionTypes(solution, IsTestProject);
            foreach (var calls in remaining.ToList())
            {
                var project = solution.Projects.FirstOrDefault(x => string.Equals(
                    x.FilePath, calls.Key, StringComparison.OrdinalIgnoreCase));
                if (project == null || await project.GetCompilationAsync(cancellationToken) is not { } compilation) continue;

                var types = await solutionTypes.ForAsync(project, !calls.First().IsTestProject, cancellationToken);
                var found = calls.SelectMany(x => Resolve(x, compilation, types)).ToHashSet();
                await SaveCallsAsync(found, calls.First().MemberIds, origin);
                remaining.Remove(calls);
            }
        }

        if (remaining.Count > 0)
            _context.Logger?.Warning(
                "The calls through interfaces of {Count} project(s) aren't saved, because no solution has the projects: {Projects}",
                remaining.Count,
                string.Join(", ", remaining.Select(x => x.Key)));
    }

    private static IEnumerable<PendingInvocation> Resolve(OpenCall call, Compilation compilation, KnownTypes types)
    {
        if (DocumentationCommentId.GetFirstSymbolForDeclarationId(call.Call.TargetKey!, compilation) is not
            IMethodSymbol method)
            return [];

        ITypeSymbol? TypeOf(string reference) =>
            DocumentationCommentId.GetFirstSymbolForReferenceId(reference, compilation) as ITypeSymbol;

        // IHandler<Order>.Handle, not the Handle of any IHandler.
        if (TypeOf(call.DeclaringType) is INamedTypeSymbol declaring)
            method = declaring.GetMembers(method.Name).OfType<IMethodSymbol>()
                .FirstOrDefault(x => SymbolIds.Same(x, method)) ?? method;
        var objects = call.Objects
            .Select(x => TypeOf(x.Type) is { } type ? new ObjectType(type, x.IsExact) : null)
            .OfType<ObjectType>()
            .ToList();
        if (objects.Count == 0) objects.Add(new ObjectType(method.ContainingType, false));

        var targets = CallTargets.Of(method, objects, types);
        var kind = targets.Count > 1 ? LinkKind.Possible : LinkKind.Direct;
        return targets.Select(x => call.Call with { TargetKey = GetSymbolKey(x.OriginalDefinition), Kind = kind });
    }

    /// <summary>A name for a type that another compilation understands. What stands for <c>T</c> is left out.</summary>
    private static string ReferenceTo(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol parameter)
            return parameter.ConstraintTypes.OfType<INamedTypeSymbol>().FirstOrDefault() is { } constraint
                ? ReferenceTo(constraint)
                : "T:System.Object";

        return DocumentationCommentId.CreateReferenceId(HasTypeParameter(type) ? type.OriginalDefinition : type);

        static bool HasTypeParameter(ITypeSymbol type)
        {
            return type is ITypeParameterSymbol ||
                   (type is IArrayTypeSymbol array && HasTypeParameter(array.ElementType)) ||
                   (type is INamedTypeSymbol named && named.TypeArguments.Any(HasTypeParameter));
        }
    }

    private static SyntaxTokenList GetModifiers(MemberDeclarationSyntax declaration)
    {
        return declaration switch
        {
            BaseTypeDeclarationSyntax baseTypeDeclaration => baseTypeDeclaration.Modifiers,
            BaseMethodDeclarationSyntax baseMethodDeclaration => baseMethodDeclaration.Modifiers,
            BasePropertyDeclarationSyntax basePropertyDeclaration => basePropertyDeclaration.Modifiers,
            BaseFieldDeclarationSyntax baseFieldDeclaration => baseFieldDeclaration.Modifiers,
            EnumMemberDeclarationSyntax => default,
            _ => default
        };
    }

    private static List<string> GetModifierStrings(SyntaxTokenList modifiers)
    {
        return modifiers.Select(x => x.Text).ToList();
    }

    private static List<string> GetAttributeStrings(SyntaxList<AttributeListSyntax> attributeLists)
    {
        return attributeLists.Select(x => x.ToString()).ToList();
    }

    private static CodeLocation CreateLocation(SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return new CodeLocation(
            span.StartLinePosition.Line,
            span.StartLinePosition.Character,
            span.EndLinePosition.Line,
            span.EndLinePosition.Character);
    }

    private static string GetSymbolKey(ISymbol symbol)
    {
        return symbol.GetDocumentationCommentId()
               ?? $"{symbol.Kind}:{symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}";
    }

    private sealed class AnalysisState
    {
        private readonly HashSet<string> _projectDocumentPaths;
        private readonly Dictionary<string, int> _sharedMemberIds;

        public AnalysisState(
            HashSet<string> projectDocumentPaths,
            Dictionary<string, int> sharedMemberIds,
            IReadOnlyCollection<string> testFrameworks,
            string projectPath,
            bool isTestProject,
            Func<SyntaxTree, SemanticModel?> modelOf)
        {
            ProjectPath = projectPath;
            IsTestProject = isTestProject;
            Objects = new ObjectKnowledge(modelOf);
            _projectDocumentPaths = projectDocumentPaths;
            _sharedMemberIds = sharedMemberIds;
            TestFrameworks = testFrameworks;
        }

        /// <summary>The test frameworks that the project uses.</summary>
        public IReadOnlyCollection<string> TestFrameworks { get; }

        public string ProjectPath { get; }

        public bool IsTestProject { get; }

        public ObjectKnowledge Objects { get; }

        public List<OpenCall> OpenCalls { get; } = [];

        public int TestsFoundByName { get; set; }

        /// <summary>
        /// Object row per (file, type) declaration. A partial type has one row per file that declares part of it.
        /// </summary>
        public Dictionary<string, int> DeclarationObjectIds { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Shared across all project analyses in a solution run. Populated as members are
        /// persisted; cross-project targets are resolvable here once their containing project
        /// has been analyzed (topological order guarantees this for production→test direction).
        /// </summary>
        public Dictionary<string, int> MemberIds => _sharedMemberIds;

        public HashSet<PendingInvocation> Invocations { get; } = new();

        /// <summary>
        /// Returns true if the symbol's source file is within the current project's document set.
        /// </summary>
        public bool IsProjectSymbol(ISymbol symbol)
        {
            return symbol.Locations.Any(location =>
                location.IsInSource &&
                location.SourceTree?.FilePath != null &&
                _projectDocumentPaths.Contains(location.SourceTree.FilePath));
        }
    }

    private sealed record PendingMember(string SymbolKey, ISymbol Symbol, MemberModel Model, DetectedTest Test);

    private sealed record PendingInvocation(
        string SourceKey,
        string? TargetKey,
        string FullString,
        CodeLocation Location,
        LinkKind Kind);

    /// <summary>A call whose object decides which method runs. The types are names, since the compilation doesn't stay.</summary>
    /// <param name="Call">The call, with the method that it names.</param>
    private sealed record OpenCall(
        PendingInvocation Call,
        string ProjectPath,
        bool IsTestProject,
        string DeclaringType,
        IReadOnlyList<(string Type, bool IsExact)> Objects,
        IReadOnlyDictionary<string, int> MemberIds);
}
