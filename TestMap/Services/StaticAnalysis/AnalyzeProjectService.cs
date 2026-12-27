using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Rules;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis.Assertions;

namespace TestMap.Services.StaticAnalysis;

using CodeLocation = Models.Code.Location;
using RoslynProject = Project;

public class AnalyzeProjectService : IAnalyzeProjectService
{
    private readonly ProjectContext _context;
    private readonly CSharpProjectRepository _cSharpProjectRepository;
    private readonly CSharpSolutionRepository _cSharpSolutionRepository;
    private readonly FileRepository _fileRepository;
    private readonly ObjectRepository _objectRepository;
    private readonly MemberRepository _memberRepository;
    private readonly ObjectRelationshipRepository _objectRelationshipRepository;
    private readonly MemberRelationshipRepository _memberRelationshipRepository;
    private readonly InvocationRepository _invocationRepository;
    private readonly RuleAuditRepository _ruleAuditRepository;
    private readonly IStaticAnalysisWorkspace _staticAnalysisWorkspace;
    private readonly SourceTestMappingRefreshService _sourceTestMappingRefreshService;
    private readonly AssertionPatternCatalog _assertions;
    private readonly AssertionStrengthAnalyzer _assertionStrengthAnalyzer;
    private readonly TestAssertionStrengthRepository _assertionStrengthRepository;
    private readonly Dictionary<string, HashSet<string>> _dispatchTargetAliases = new(StringComparer.Ordinal);

    public AnalyzeProjectService(
        ProjectContext context,
        CSharpProjectRepository cSharpProjectRepository,
        CSharpSolutionRepository cSharpSolutionRepository,
        FileRepository fileRepository,
        ObjectRepository objectRepository,
        MemberRepository memberRepository,
        ObjectRelationshipRepository objectRelationshipRepository,
        MemberRelationshipRepository memberRelationshipRepository,
        InvocationRepository invocationRepository,
        RuleAuditRepository ruleAuditRepository,
        IStaticAnalysisWorkspace staticAnalysisWorkspace,
        SourceTestMappingRefreshService sourceTestMappingRefreshService,
        TestAssertionStrengthRepository assertionStrengthRepository)
    {
        _context = context;
        _cSharpProjectRepository = cSharpProjectRepository;
        _cSharpSolutionRepository = cSharpSolutionRepository;
        _fileRepository = fileRepository;
        _objectRepository = objectRepository;
        _memberRepository = memberRepository;
        _objectRelationshipRepository = objectRelationshipRepository;
        _memberRelationshipRepository = memberRelationshipRepository;
        _invocationRepository = invocationRepository;
        _ruleAuditRepository = ruleAuditRepository;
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

        var state = new AnalysisState(projectDocumentPaths, sharedMemberIds);

        foreach (var document in project.Documents)
        {
            if (!CSharpAnalysisRules.ShouldAnalyzeDocument(document.FilePath)) continue;

            await AnalyzeDocumentAsync(document, compilation, analysisProject, state, origin);
        }

        await PersistRelationshipsAsync(state);
    }

    public Task RefreshSourceTestMappingsAsync(
        IReadOnlyCollection<int> observedMemberIds,
        MemberAnalysisOrigin origin,
        CancellationToken cancellationToken = default)
    {
        var solutionIds = _context.Project.Solutions
            .Select(x => x.Id)
            .Where(x => x > 0)
            .Distinct()
            .ToList();
        return _sourceTestMappingRefreshService.RefreshAsync(
            _context.Project.DbId,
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
        var solutionModel =
            _context.Project.Solutions.FirstOrDefault(x => x.Projects.Contains(analysisProject.FilePath));
        if (solutionModel == null)
            throw new InvalidOperationException($"No solution mapping was found for {analysisProject.FilePath}.");

        solutionModel.ProjectId = _context.Project.DbId;
        analysisProject.SolutionId = await _cSharpSolutionRepository.InsertOrUpdateAsync(solutionModel);
        solutionModel.Id = analysisProject.SolutionId;

        analysisProject.Id = await _cSharpProjectRepository.InsertOrUpdateAsync(analysisProject);
        await _ruleAuditRepository.UpsertRuleDefinitionsAsync(RuleDefinitionRegistry.All);
        await _ruleAuditRepository.ReplaceProjectDecisionsAsync(
            _context.Project.DbId,
            analysisProject.Id,
            analysisProject.BuildMetadata.RuleDecisions);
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

        var fileId = await EnsureFilePersistedAsync(root, analysisProject.Id, document.FilePath);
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

            // A partial type has one declaration per file. Each declaration gets the object row
            // of its own file (objects are identified by file), so its members keep a correct
            // file path; skipping later declarations dropped every member outside the first file.
            var declarationKey = $"{fileId}|{objectKey}";
            if (!state.DeclarationObjectIds.TryGetValue(declarationKey, out var objectId))
            {
                var objectModel = CreateObjectModel(objectDeclaration, objectSymbol, fileId);
                objectId = await _objectRepository.InsertOrUpdateAsync(objectModel);
                state.DeclarationObjectIds[declarationKey] = objectId;
            }

            // Type-level relationships are recorded once, against the first declaration's row.
            if (state.ObjectIds.TryAdd(objectKey, objectId))
                CollectObjectRelationships(objectSymbol, objectKey, state);

            foreach (var memberDeclaration in GetMemberDeclarations(objectDeclaration))
            foreach (var pendingMember in CreateMembers(memberDeclaration, semanticModel, objectId, origin))
            {
                if (state.MemberIds.ContainsKey(pendingMember.SymbolKey)) continue;

                var memberId = await _memberRepository.InsertOrUpdateAsync(pendingMember.Model);
                state.MemberIds[pendingMember.SymbolKey] = memberId;
                if (pendingMember.Model.IsTestMember)
                    await _assertionStrengthRepository.SaveForMemberAsync(
                        memberId,
                        _assertionStrengthAnalyzer.Analyze(memberDeclaration, semanticModel),
                        origin);
                CollectDispatchAliases(pendingMember.Symbol, pendingMember.SymbolKey);

                CollectSignatureRelationships(objectKey, pendingMember.Symbol, pendingMember.SymbolKey, state);
                CollectBodyRelationships(
                    objectKey,
                    pendingMember.SymbolKey,
                    memberDeclaration,
                    pendingMember.Model.IsTestMember,
                    pendingMember.Symbol,
                    document.FilePath,
                    semanticModel,
                    state);
            }
        }
    }

    private async Task<int> EnsureFilePersistedAsync(SyntaxNode root, int analysisProjectId, string filePath)
    {
        var usingStatements = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Select(x => x.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var fileModel = new FileModel(usingStatements, analysisProjectId, filePath);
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

    private ObjectModel CreateObjectModel(BaseTypeDeclarationSyntax declaration, INamedTypeSymbol symbol, int fileId)
    {
        var members = GetMemberDeclarations(declaration).ToList();
        var testFramework = members
            .Select(ResolveTestFramework)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;

        return new ObjectModel(
            GetAttributeStrings(declaration.AttributeLists),
            GetModifierStrings(declaration.Modifiers),
            CreateLocation(declaration),
            fileId: fileId,
            @namespace: symbol.ContainingNamespace?.ToDisplayString() ?? string.Empty,
            name: symbol.Name,
            kind: CSharpAnalysisRules.GetObjectKind(symbol),
            docString: symbol.GetDocumentationCommentXml() ?? string.Empty,
            fullString: declaration.ToFullString().Trim(),
            isTestObject: members.Any(IsTestMember),
            testFramework: testFramework);
    }

    private IEnumerable<PendingMember> CreateMembers(MemberDeclarationSyntax declaration, SemanticModel semanticModel,
        int objectId, MemberAnalysisOrigin origin)
    {
        switch (declaration)
        {
            case FieldDeclarationSyntax fieldDeclaration:
            {
                foreach (var variable in fieldDeclaration.Declaration.Variables)
                {
                    var symbol = semanticModel.GetDeclaredSymbol(variable) as IFieldSymbol;
                    if (symbol == null) continue;

                    yield return new PendingMember(
                        GetSymbolKey(symbol),
                        symbol,
                        CreateMemberModel(fieldDeclaration, symbol, objectId, variable.Identifier.Text, "field", origin));
                }

                yield break;
            }
            case EventFieldDeclarationSyntax eventFieldDeclaration:
            {
                foreach (var variable in eventFieldDeclaration.Declaration.Variables)
                {
                    var symbol = semanticModel.GetDeclaredSymbol(variable) as IEventSymbol;
                    if (symbol == null) continue;

                    yield return new PendingMember(
                        GetSymbolKey(symbol),
                        symbol,
                        CreateMemberModel(eventFieldDeclaration, symbol, objectId, variable.Identifier.Text, "event", origin));
                }

                yield break;
            }
            default:
            {
                var symbol = semanticModel.GetDeclaredSymbol(declaration);
                if (symbol is not ISymbol memberSymbol) yield break;

                yield return new PendingMember(
                    GetSymbolKey(memberSymbol),
                    memberSymbol,
                    CreateMemberModel(declaration, memberSymbol, objectId, memberSymbol.Name,
                        CSharpAnalysisRules.GetMemberKind(memberSymbol), origin));
                yield break;
            }
        }
    }

    private MemberModel CreateMemberModel(
        MemberDeclarationSyntax declaration,
        ISymbol symbol,
        int objectId,
        string name,
        string kind,
        MemberAnalysisOrigin origin)
    {
        var isTestMember = IsTestMember(declaration);

        return new MemberModel(
            GetAttributeStrings(declaration.AttributeLists),
            GetModifierStrings(GetModifiers(declaration)),
            isTestMember ? GetTestCategories(declaration) : [],
            CreateLocation(declaration),
            objectEntityId: objectId,
            name: name,
            kind: kind,
            docString: symbol.GetDocumentationCommentXml() ?? string.Empty,
            fullString: declaration.ToFullString().Trim(),
            isTestMember: isTestMember,
            testIntent: string.Empty,
            isGenerated: false,
            testMetadataSource: string.Empty,
            testMetadataConfidence: null,
            testMetadataPromptVersion: string.Empty,
            // Member identity key. FullyQualifiedFormat omits parameters, so same-name overloads
            // shared one key and overwrote each other's row; the documentation id names the
            // parameter types (and ref/out), so each overload keeps its own row.
            signature: GetSymbolKey(symbol),
            originKind: origin.Kind,
            originAttemptId: origin.AttemptId);
    }

    private void CollectObjectRelationships(INamedTypeSymbol symbol, string objectKey, AnalysisState state)
    {
        if (symbol.ContainingType != null && state.IsProjectSymbol(symbol.ContainingType))
            state.ObjectRelationships.Add(new PendingRelationship(objectKey, GetSymbolKey(symbol.ContainingType),
                "contained_by"));

        if (symbol.BaseType != null &&
            symbol.BaseType.SpecialType != SpecialType.System_Object &&
            state.IsProjectSymbol(symbol.BaseType))
            state.ObjectRelationships.Add(new PendingRelationship(objectKey, GetSymbolKey(symbol.BaseType),
                "inherits"));

        foreach (var interfaceType in symbol.Interfaces.Where(state.IsProjectSymbol))
            state.ObjectRelationships.Add(new PendingRelationship(objectKey, GetSymbolKey(interfaceType),
                "implements"));
    }

    private void CollectSignatureRelationships(string objectKey, ISymbol memberSymbol, string memberKey,
        AnalysisState state)
    {
        foreach (var typeSymbol in GetReferencedTypes(memberSymbol).Where(state.IsProjectSymbol))
            state.ObjectRelationships.Add(new PendingRelationship(objectKey, GetSymbolKey(typeSymbol), "uses"));

        foreach (var relatedMember in GetReferencedMembersFromSignature(memberSymbol).Where(state.IsProjectSymbol))
        {
            state.MemberRelationships.Add(new PendingRelationship(memberKey, GetSymbolKey(relatedMember),
                "references"));
            if (relatedMember.ContainingType != null && state.IsProjectSymbol(relatedMember.ContainingType))
                state.ObjectRelationships.Add(new PendingRelationship(objectKey,
                    GetSymbolKey(relatedMember.ContainingType), "uses"));
        }
    }

    private void CollectBodyRelationships(
        string objectKey,
        string memberKey,
        MemberDeclarationSyntax declaration,
        bool isTestMember,
        ISymbol memberSymbol,
        string callerFilePath,
        SemanticModel semanticModel,
        AnalysisState state)
    {
        foreach (var node in declaration.DescendantNodes())
        {
            if (node is not InvocationExpressionSyntax
                and not ObjectCreationExpressionSyntax
                and not IdentifierNameSyntax
                and not MemberAccessExpressionSyntax)
                continue;

            var symbol = ResolveReferencedSymbol(node, semanticModel);
            if (isTestMember &&
                node is InvocationExpressionSyntax assertionInvocation &&
                (symbol == null || !state.IsProjectSymbol(symbol)) &&
                _assertions.Match(assertionInvocation, symbol) != null)
            {
                state.Invocations.Add(new PendingInvocation(
                    memberKey,
                    null,
                    node.ToFullString().Trim(),
                    CreateLocation(node),
                    true,
                    "AssertionOnly",
                    symbol,
                    node,
                    memberSymbol,
                    callerFilePath));
                continue;
            }

            var invocationLike = node is InvocationExpressionSyntax or ObjectCreationExpressionSyntax;
            // Cross-project invocation: the symbol is in another project within the solution
            // (IsInSource = true) but not in the current project's document set. Record the
            // invocation edge so BFS in MethodSelectionService can traverse test→production
            // and production→production boundaries across project boundaries.
            // Relationship and object-dependency recording remain project-scoped to avoid
            // cross-project noise in those tables.
            if (invocationLike &&
                symbol != null &&
                !state.IsProjectSymbol(symbol) &&
                AnalysisState.IsSolutionSymbol(symbol) &&
                symbol is IMethodSymbol)
            {
                state.Invocations.Add(new PendingInvocation(
                    memberKey,
                    GetSymbolKey(symbol),
                    node.ToFullString().Trim(),
                    CreateLocation(node),
                    IsAssertionInvocation(node, isTestMember, symbol),
                    "Resolved",
                    symbol,
                    node,
                    memberSymbol,
                    callerFilePath));
                foreach (var targetKey in GetDispatchAliasKeys(symbol))
                    state.Invocations.Add(new PendingInvocation(
                        memberKey,
                        targetKey,
                        node.ToFullString().Trim(),
                        CreateLocation(node),
                        IsAssertionInvocation(node, isTestMember, symbol),
                        "Resolved",
                        symbol,
                        node,
                        memberSymbol,
                        callerFilePath));
                continue;
            }

            if (symbol == null || !state.IsProjectSymbol(symbol)) continue;

            var relationshipType = CSharpAnalysisRules.GetMemberRelationshipType(node, symbol);
            if (relationshipType != null)
            {
                var targetMemberKey = GetSymbolKey(symbol);
                state.MemberRelationships.Add(new PendingRelationship(memberKey, targetMemberKey, relationshipType));

                if (invocationLike)
                {
                    // Direct invocation edge (always record for all member kinds —
                    // production→production edges are needed by MethodSelectionService BFS).
                    state.Invocations.Add(new PendingInvocation(
                        memberKey,
                        GetSymbolKey(symbol),
                        node.ToFullString().Trim(),
                        CreateLocation(node),
                        IsAssertionInvocation(node, isTestMember, symbol),
                        "Resolved",
                        symbol,
                        node,
                        memberSymbol,
                        callerFilePath));
                    // Dispatch alias keys: interface/abstract → concrete implementations
                    // pre-built by CollectDispatchAliases; O(1) lookup, no type walk.
                    foreach (var aliasTargetKey in GetDispatchAliasKeys(symbol))
                        state.Invocations.Add(new PendingInvocation(
                            memberKey,
                            aliasTargetKey,
                            node.ToFullString().Trim(),
                            CreateLocation(node),
                            IsAssertionInvocation(node, isTestMember, symbol),
                            "Resolved",
                            symbol,
                            node,
                            memberSymbol,
                            callerFilePath));
                }
            }

            if (symbol.ContainingType != null && state.IsProjectSymbol(symbol.ContainingType))
                state.ObjectRelationships.Add(new PendingRelationship(objectKey, GetSymbolKey(symbol.ContainingType),
                    "uses"));
        }
    }

    private async Task PersistRelationshipsAsync(AnalysisState state)
    {
        foreach (var relationship in state.ObjectRelationships)
        {
            if (!state.ObjectIds.TryGetValue(relationship.SourceKey, out var sourceId) ||
                !state.ObjectIds.TryGetValue(relationship.TargetKey, out var targetId) ||
                (sourceId == targetId && relationship.RelationshipType == "uses"))
                continue;

            await _objectRelationshipRepository.InsertOrUpdateAsync(
                new ObjectRelationshipModel(sourceId, targetId, relationship.RelationshipType));
        }

        foreach (var relationship in state.MemberRelationships)
        {
            if (!state.MemberIds.TryGetValue(relationship.SourceKey, out var sourceId) ||
                !state.MemberIds.TryGetValue(relationship.TargetKey, out var targetId) ||
                sourceId == targetId)
                continue;

            await _memberRelationshipRepository.InsertOrUpdateAsync(
                new MemberRelationshipModel(sourceId, targetId, relationship.RelationshipType));
        }

        foreach (var invocation in state.Invocations)
        {
            if (!state.MemberIds.TryGetValue(invocation.SourceKey, out var memberId)) continue;

            int? invokedMemberId = null;
            if (invocation.TargetKey != null)
            {
                if (!state.MemberIds.TryGetValue(invocation.TargetKey, out var resolvedInvokedMemberId))
                {
                    await _invocationRepository.InsertOrUpdateAsync(
                        new InvocationModel(
                            invocation.Location,
                            memberId: memberId,
                            invokedMemberId: null,
                            isAssertion: invocation.IsAssertion,
                            fullString: invocation.FullString,
                            resolutionStatus: "UnresolvedTarget",
                            targetSymbol: invocation.TargetSymbol,
                            syntaxKind: invocation.SyntaxKind,
                            callerMemberSymbol: invocation.CallerMemberSymbol,
                            callerFilePath: invocation.CallerFilePath));
                    continue;
                }

                invokedMemberId = resolvedInvokedMemberId;
            }

            await _invocationRepository.InsertOrUpdateAsync(
                new InvocationModel(
                    invocation.Location,
                    memberId: memberId,
                    invokedMemberId: invokedMemberId,
                    isAssertion: invocation.IsAssertion,
                    fullString: invocation.FullString,
                    resolutionStatus: invocation.ResolutionStatus,
                    targetSymbol: invocation.TargetSymbol,
                    syntaxKind: invocation.SyntaxKind,
                    callerMemberSymbol: invocation.CallerMemberSymbol,
                    callerFilePath: invocation.CallerFilePath));
        }
    }

    private bool IsAssertionInvocation(SyntaxNode node, bool isTestMember, ISymbol symbol)
    {
        return isTestMember &&
               node is InvocationExpressionSyntax invocationExpression &&
               _assertions.Match(invocationExpression, symbol) != null;
    }

    private void CollectDispatchAliases(ISymbol memberSymbol, string memberKey)
    {
        if (memberSymbol is not IMethodSymbol methodSymbol) return;

        foreach (var explicitInterfaceImplementation in methodSymbol.ExplicitInterfaceImplementations)
            AddDispatchAlias(GetSymbolKey(explicitInterfaceImplementation.OriginalDefinition), memberKey);

        if (methodSymbol.ContainingType != null)
            foreach (var interfaceType in methodSymbol.ContainingType.AllInterfaces)
            foreach (var interfaceMember in interfaceType.GetMembers(methodSymbol.Name).OfType<IMethodSymbol>())
            {
                var implementation = methodSymbol.ContainingType.FindImplementationForInterfaceMember(interfaceMember);
                if (implementation is IMethodSymbol implementationMethod &&
                    SymbolEqualityComparer.Default.Equals(
                        implementationMethod.OriginalDefinition,
                        methodSymbol.OriginalDefinition))
                    AddDispatchAlias(GetSymbolKey(interfaceMember.OriginalDefinition), memberKey);
            }

        for (var overridden = methodSymbol.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
            AddDispatchAlias(GetSymbolKey(overridden.OriginalDefinition), memberKey);
    }

    private void AddDispatchAlias(string dispatchTargetKey, string implementationKey)
    {
        if (!_dispatchTargetAliases.TryGetValue(dispatchTargetKey, out var implementationKeys))
        {
            implementationKeys = new HashSet<string>(StringComparer.Ordinal);
            _dispatchTargetAliases[dispatchTargetKey] = implementationKeys;
        }

        implementationKeys.Add(implementationKey);
    }

    private IReadOnlyCollection<string> GetDispatchAliasKeys(ISymbol dispatchTarget)
    {
        return _dispatchTargetAliases.TryGetValue(GetSymbolKey(dispatchTarget), out var implementationKeys)
            ? implementationKeys
            : [];
    }

    private string ResolveTestFramework(MemberDeclarationSyntax declaration)
    {
        foreach (var framework in _context.Project.Config.RuntimeConfig.Frameworks ??
                                  new Dictionary<string, List<string>>())
            if (declaration.AttributeLists
                .SelectMany(x => x.Attributes)
                .Any(attribute => framework.Value.Contains(attribute.Name.ToString())))
                return framework.Key;

        return string.Empty;
    }

    private bool IsTestMember(MemberDeclarationSyntax declaration)
    {
        return !string.IsNullOrWhiteSpace(ResolveTestFramework(declaration));
    }

    private static List<string> GetTestCategories(MemberDeclarationSyntax declaration)
    {
        return declaration.AttributeLists
            .SelectMany(x => x.Attributes)
            .Select(x => x.Name.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<ITypeSymbol> GetReferencedTypes(ISymbol symbol)
    {
        var types = new List<ITypeSymbol>();

        switch (symbol)
        {
            case IMethodSymbol methodSymbol:
                AddType(types, methodSymbol.ReturnType);
                foreach (var parameter in methodSymbol.Parameters) AddType(types, parameter.Type);

                break;
            case IPropertySymbol propertySymbol:
                AddType(types, propertySymbol.Type);
                foreach (var parameter in propertySymbol.Parameters) AddType(types, parameter.Type);

                break;
            case IFieldSymbol fieldSymbol:
                AddType(types, fieldSymbol.Type);
                break;
            case IEventSymbol eventSymbol:
                AddType(types, eventSymbol.Type);
                break;
        }

        return types;
    }

    private static IEnumerable<ISymbol> GetReferencedMembersFromSignature(ISymbol symbol)
    {
        if (symbol is IPropertySymbol propertySymbol)
        {
            if (propertySymbol.GetMethod != null) yield return propertySymbol.GetMethod;

            if (propertySymbol.SetMethod != null) yield return propertySymbol.SetMethod;
        }
    }

    private static void AddType(List<ITypeSymbol> types, ITypeSymbol? typeSymbol)
    {
        if (typeSymbol == null) return;

        types.Add(typeSymbol);

        if (typeSymbol is INamedTypeSymbol namedType)
            foreach (var argument in namedType.TypeArguments.OfType<ITypeSymbol>())
                types.Add(argument);
    }

    private static ISymbol? ResolveReferencedSymbol(SyntaxNode node, SemanticModel semanticModel)
    {
        var info = semanticModel.GetSymbolInfo(node);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();

        return symbol switch
        {
            // Extension method called in reduced form (e.g. "hello".Shout()).
            // ReducedFrom gives the original static declaration, whose symbol key matches
            // what was stored when the declaring project was analyzed.
            IMethodSymbol { ReducedFrom: not null } reducedMethod
                => reducedMethod.ReducedFrom.OriginalDefinition,
            IMethodSymbol methodSymbol => methodSymbol.OriginalDefinition,
            IPropertySymbol propertySymbol => propertySymbol,
            IFieldSymbol fieldSymbol => fieldSymbol,
            IEventSymbol eventSymbol => eventSymbol,
            _ => null
        };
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

        public AnalysisState(HashSet<string> projectDocumentPaths, Dictionary<string, int> sharedMemberIds)
        {
            _projectDocumentPaths = projectDocumentPaths;
            _sharedMemberIds = sharedMemberIds;
        }

        public Dictionary<string, int> ObjectIds { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Object row per (file, type) declaration. Equals <see cref="ObjectIds"/> except for
        /// partial types, which have one row per file that declares part of them.
        /// </summary>
        public Dictionary<string, int> DeclarationObjectIds { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Shared across all project analyses in a solution run. Populated as members are
        /// persisted; cross-project targets are resolvable here once their containing project
        /// has been analyzed (topological order guarantees this for production→test direction).
        /// </summary>
        public Dictionary<string, int> MemberIds => _sharedMemberIds;

        public HashSet<PendingRelationship> ObjectRelationships { get; } = new();
        public HashSet<PendingRelationship> MemberRelationships { get; } = new();
        public HashSet<PendingInvocation> Invocations { get; } = new();

        /// <summary>
        /// Returns true if the symbol's source file is within the current project's document set.
        /// Used to scope relationship and object-dependency recording to the current project.
        /// </summary>
        public bool IsProjectSymbol(ISymbol symbol)
        {
            return symbol.Locations.Any(location =>
                location.IsInSource &&
                location.SourceTree?.FilePath != null &&
                _projectDocumentPaths.Contains(location.SourceTree.FilePath));
        }

        /// <summary>
        /// Returns true if the symbol has any source location, meaning it belongs to a project
        /// in the current solution rather than an external assembly (BCL, NuGet package).
        /// BCL methods have no <see cref="Location.IsInSource"/> locations and are excluded.
        /// </summary>
        public static bool IsSolutionSymbol(ISymbol symbol)
        {
            return symbol.Locations.Any(location => location.IsInSource);
        }
    }

    private sealed record PendingMember(string SymbolKey, ISymbol Symbol, MemberModel Model);

    private sealed record PendingRelationship(string SourceKey, string TargetKey, string RelationshipType);

    private sealed record PendingInvocation(
        string SourceKey,
        string? TargetKey,
        string FullString,
        CodeLocation Location,
        bool IsAssertion,
        string ResolutionStatus,
        ISymbol? TargetSymbolValue,
        SyntaxNode SyntaxNode,
        ISymbol CallerMemberSymbolValue,
        string CallerFilePath)
    {
        public string TargetSymbol { get; } = TargetSymbolValue?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? string.Empty;
        public string SyntaxKind { get; } = SyntaxNode.Kind().ToString();
        public string CallerMemberSymbol { get; } = CallerMemberSymbolValue.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }
}
