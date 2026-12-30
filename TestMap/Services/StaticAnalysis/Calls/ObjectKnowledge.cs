using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>
/// Finds out from the code what type an object has. It follows variables, fields, conditions and methods that create
/// the object. It doesn't follow the order of statements: a variable that is set twice can be either.
/// </summary>
/// <param name="modelOf">The semantic model of a file, or null when the file can't be read here.</param>
internal sealed class ObjectKnowledge(Func<SyntaxTree, SemanticModel?> modelOf)
{
    private const int MaxDepth = 6;

    private static readonly HashSet<string> MockLibraries = new(StringComparer.Ordinal)
    {
        "Moq", "NSubstitute", "FakeItEasy", "Rhino", "Telerik"
    };

    private readonly Dictionary<string, IReadOnlyList<ObjectType>> _fields = new(StringComparer.Ordinal);

    /// <summary>
    /// The types that the object of a call can have. None when it is a mock: a call on it runs no code of the
    /// solution, and one in the setup of a mock runs nothing at all.
    /// </summary>
    public IReadOnlyList<ObjectType> ObjectOf(
        SyntaxNode call, IMethodSymbol called, SemanticModel model, CallerState caller)
    {
        var receiver = CallSites.ReceiverOf(call);
        if (receiver is null or BaseExpressionSyntax) return OnThis(called.ContainingType, caller);
        // T.Parse(...), where T is known.
        if (model.GetSymbolInfo(receiver).Symbol is ITypeSymbol type) return [new ObjectType(caller.Resolve(type), true)];

        return Describe(receiver, model, caller, 0);
    }

    /// <summary>What a method knows when it is called here.</summary>
    /// <param name="target">The method that runs, which can be another one than the call names.</param>
    public CallerState Enter(
        SyntaxNode call,
        IMethodSymbol called,
        IMethodSymbol target,
        IReadOnlyList<ObjectType> objects,
        SemanticModel model,
        CallerState caller,
        int depth = 0)
    {
        if (depth > MaxDepth) return CallerState.Unknown;

        var type = target.MethodKind == MethodKind.Constructor
            ? call is ConstructorInitializerSyntax ? caller.This : caller.Resolve(target.ContainingType) as INamedTypeSymbol
            : !target.IsStatic && objects is [{ IsExact: true, Type: INamedTypeSymbol exact }]
                ? exact
                : null;
        var state = CallerState.Unknown.WithTypeArgumentsOf(
            type ?? caller.Resolve(target.ContainingType) as INamedTypeSymbol ?? target.ContainingType) with { This = type };

        var constructed = called.GetConstructedReducedFrom() ?? called;
        if (constructed.TypeParameters.Length == target.TypeParameters.Length)
        {
            var known = state.TypeArguments;
            for (var index = 0; index < target.TypeParameters.Length; index++)
                if (caller.Resolve(constructed.TypeArguments[index]) is var argument and not ITypeParameterSymbol)
                    known = known.SetItem(CallerState.KeyOf(target.OriginalDefinition.TypeParameters[index]), argument);
            state = state with { TypeArguments = known };
        }

        var arguments = model.GetOperation(call) switch
        {
            IInvocationOperation invocation => invocation.Arguments,
            IObjectCreationOperation creation => creation.Arguments,
            _ => ImmutableArray<IArgumentOperation>.Empty
        };
        foreach (var argument in arguments)
            if (argument is { Parameter: { } parameter, ArgumentKind: ArgumentKind.Explicit } &&
                parameter.Ordinal < target.Parameters.Length)
                state = state with
                {
                    Arguments = state.Arguments.SetItem(
                        CallerState.KeyOf(target.OriginalDefinition.Parameters[parameter.Ordinal]),
                        Describe(argument.Value, caller, depth))
                };
        return state;
    }

    private static IReadOnlyList<ObjectType> OnThis(INamedTypeSymbol declared, CallerState caller)
    {
        return caller.This == null
            ? [new ObjectType(caller.Resolve(declared), false)]
            : [new ObjectType(caller.This, true)];
    }

    private IReadOnlyList<ObjectType> Describe(
        ExpressionSyntax expression, SemanticModel model, CallerState caller, int depth)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized) expression = parenthesized.Expression;
        if (expression is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } sure)
            return Describe(sure.Operand, model, caller, depth);

        var operation = model.GetOperation(expression);
        if (operation != null) return Describe(operation, caller, depth);

        var type = model.GetTypeInfo(expression).Type;
        return type == null ? [] : [new ObjectType(caller.Resolve(type), false)];
    }

    private IReadOnlyList<ObjectType> Describe(IOperation operation, CallerState caller, int depth)
    {
        if (depth <= MaxDepth && Known(operation, caller, depth + 1) is { } known) return known;

        return operation.Type == null ? [] : [new ObjectType(caller.Resolve(operation.Type), false)];
    }

    /// <summary>Null when the code says no more than the declared type.</summary>
    private IReadOnlyList<ObjectType>? Known(IOperation operation, CallerState caller, int depth)
    {
        switch (operation)
        {
            case IObjectCreationOperation { Type: { } type }:
                return [new ObjectType(caller.Resolve(type), true)];

            case ITypeParameterObjectCreationOperation { Type: { } parameter }:
                return caller.Resolve(parameter) is var created and not ITypeParameterSymbol
                    ? [new ObjectType(created, true)]
                    : null;

            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }:
                return caller.This == null ? null : [new ObjectType(caller.This, true)];

            case IConversionOperation { OperatorMethod: null } conversion:
                return Converted(conversion, caller, depth);

            case IConditionalOperation { WhenFalse: { } whenFalse } conditional:
                return Either([conditional.WhenTrue, whenFalse], caller, depth);

            case ICoalesceOperation coalesce:
                return Either([coalesce.Value, coalesce.WhenNull], caller, depth);

            case IConditionalAccessInstanceOperation:
                return ConditionalObjectOf(operation) is { } instance ? Describe(instance, caller, depth) : null;

            case IAwaitOperation wait:
                return Awaited(wait.Operation, caller, depth);

            case ISimpleAssignmentOperation assignment:
                return Describe(assignment.Value, caller, depth);

            case ILocalReferenceOperation local:
                return ValuesOf(local.Local, operation.SemanticModel!, caller, depth);

            case IParameterReferenceOperation { Parameter: var parameter }:
                if (IsInMockSetup(parameter)) return [];
                return caller.Arguments.GetValueOrDefault(CallerState.KeyOf(parameter));

            case IFieldReferenceOperation field:
                return IsMockLibrary(field.Field) ? [] : ValuesOf(field.Field, field.Instance, caller, depth);

            case IPropertyReferenceOperation property:
                if (IsMockLibrary(property.Property)) return [];
                return ValuesOf(property.Property, property.Instance, caller, depth) ??
                       Returned(property.Property.GetMethod, property.Instance, null, caller, depth);

            case IInvocationOperation invocation:
                return IsMockLibrary(invocation.TargetMethod)
                    ? []
                    : Returned(invocation.TargetMethod, invocation.Instance, invocation, caller, depth);

            default:
                return null;
        }
    }

    private IReadOnlyList<ObjectType> Converted(IConversionOperation conversion, CallerState caller, int depth)
    {
        var inner = Describe(conversion.Operand, caller, depth);
        // A cast to a more special type says more than what the value was declared as.
        return conversion.IsImplicit || conversion.Type == null || inner.All(x => x.IsExact)
            ? inner
            : [new ObjectType(caller.Resolve(conversion.Type), false)];
    }

    private IReadOnlyList<ObjectType> Either(IEnumerable<IOperation> values, CallerState caller, int depth)
    {
        return values
            .Where(x => !IsNull(x))
            .SelectMany(x => Describe(x, caller, depth))
            .DistinctBy(x => (x.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), x.IsExact))
            .ToList();
    }

    private static bool IsNull(IOperation value)
    {
        while (value is IConversionOperation conversion) value = conversion.Operand;
        return value is IDefaultValueOperation || value.ConstantValue is { HasValue: true, Value: null };
    }

    private static IOperation? ConditionalObjectOf(IOperation instance)
    {
        for (var parent = instance.Parent; parent != null; parent = parent.Parent)
            if (parent is IConditionalAccessOperation access && access.Operation.Syntax == instance.Syntax)
                return access.Operation;
        return null;
    }

    private IReadOnlyList<ObjectType>? Awaited(IOperation task, CallerState caller, int depth)
    {
        while (task is IConversionOperation conversion) task = conversion.Operand;
        if (task is not IInvocationOperation invocation) return null;
        if (IsMockLibrary(invocation.TargetMethod)) return [];
        if (invocation is { TargetMethod.Name: "ConfigureAwait", Instance: { } configured })
            return Awaited(configured, caller, depth);
        if (invocation is { TargetMethod: { Name: "FromResult", ContainingType.Name: "Task" or "ValueTask" }, Arguments: [var value] })
            return Describe(value.Value, caller, depth);

        return invocation.TargetMethod.IsAsync
            ? Returned(invocation.TargetMethod, invocation.Instance, invocation, caller, depth, true)
            : null;
    }

    /// <summary>What a method or property of the solution returns, when it is clear which one runs.</summary>
    private IReadOnlyList<ObjectType>? Returned(
        IMethodSymbol? method,
        IOperation? instance,
        IInvocationOperation? call,
        CallerState caller,
        int depth,
        bool isAwaited = false)
    {
        // What an async method returns is a task, and only awaiting it gives the object.
        if (method == null || !SymbolIds.IsInSource(method) || method.IsAsync != isAwaited) return null;

        var objects = method.IsStatic || instance == null ? [] : Describe(instance, caller, depth);
        var target = method;
        if (CallTargets.DependsOnObject(method))
        {
            if (objects is not [{ IsExact: true, Type: INamedTypeSymbol exact }]) return null;
            target = CallTargets.ImplementationIn(exact, method);
        }

        if (target is null or { IsAbstract: true } ||
            target.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } code ||
            modelOf(code.SyntaxTree) is not { } model)
            return null;

        var state = call == null
            ? caller with { Arguments = CallerState.Unknown.Arguments }
            : Enter(call.Syntax, method, target, objects, call.SemanticModel!, caller, depth);
        var values = ReturnedBy(code).Select(x => ValueOf(x, model)).ToList();
        return values.Count == 0 || values.Any(x => x == null) ? null : Either(values!, state, depth);
    }

    private static IEnumerable<ExpressionSyntax> ReturnedBy(SyntaxNode method)
    {
        var arrow = method switch
        {
            MethodDeclarationSyntax { ExpressionBody: { } body } => body,
            LocalFunctionStatementSyntax { ExpressionBody: { } body } => body,
            AccessorDeclarationSyntax { ExpressionBody: { } body } => body,
            ArrowExpressionClauseSyntax body => body,
            PropertyDeclarationSyntax { ExpressionBody: { } body } => body,
            _ => null
        };
        if (arrow != null) return [arrow.Expression];

        return method
            .DescendantNodes(x => x == method || x is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<ReturnStatementSyntax>()
            .Select(x => x.Expression)
            .OfType<ExpressionSyntax>();
    }

    private IReadOnlyList<ObjectType>? ValuesOf(ILocalSymbol local, SemanticModel model, CallerState caller, int depth)
    {
        // Set by a pattern, a loop or an out parameter: only the declared type is known.
        if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax declaration ||
            declaration.SyntaxTree != model.SyntaxTree)
            return null;

        var scope = declaration.Ancestors().FirstOrDefault(x =>
            x is MemberDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
        return scope == null ? null : SetIn([scope], local, declaration.Initializer?.Value, _ => model, caller, depth);
    }

    /// <summary>
    /// The values of a field, or of a property that is one, when only its own class can set it. A protected one counts
    /// too when the type of the object is known, since then all classes that can set it are.
    /// </summary>
    private IReadOnlyList<ObjectType>? ValuesOf(ISymbol member, IOperation? instance, CallerState caller, int depth)
    {
        if (!SymbolIds.IsInSource(member) || member.IsAbstract || member.IsVirtual || member.IsOverride) return null;

        var isOwn = member.IsStatic ||
                    instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };
        var settable = member switch
        {
            IFieldSymbol { IsReadOnly: false } field => field.DeclaredAccessibility,
            IPropertySymbol { SetMethod: { IsInitOnly: false } set } => set.DeclaredAccessibility,
            _ => Accessibility.Private
        };
        if (settable is not (Accessibility.Private or Accessibility.Protected)) return null;
        if (member is IPropertySymbol property && !IsAutomatic(property)) return null;
        if (settable == Accessibility.Protected && (caller.This == null || !isOwn)) return null;

        var state = isOwn
            ? caller with { Arguments = CallerState.Unknown.Arguments }
            : CallerState.Unknown;
        var key = $"{SymbolIds.Of(member)}|{state.This?.ToDisplayString()}|" +
                  string.Join(',', state.TypeArguments.OrderBy(x => x.Key, StringComparer.Ordinal)
                      .Select(x => $"{x.Key}={x.Value.ToDisplayString()}"));
        if (_fields.TryGetValue(key, out var known)) return known.Count == 1 && known[0] == Nothing ? null : known;

        // While its values are read, the field itself is unknown.
        _fields[key] = [Nothing];
        var types = settable == Accessibility.Protected
            ? SymbolIds.BasesOf(caller.This!)
            : [member.ContainingType];
        var scopes = types.SelectMany(x => x.DeclaringSyntaxReferences).Select(x => x.GetSyntax()).ToList();
        var initializer = member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            VariableDeclaratorSyntax variable => variable.Initializer?.Value,
            PropertyDeclarationSyntax declared => declared.Initializer?.Value,
            _ => null
        };
        var values = SetIn(scopes, member, initializer, modelOf, state, depth);
        _fields[key] = values ?? [Nothing];
        return values;
    }

    /// <summary>With the conversion that a type declares itself: <c>Money price = 12;</c> is a <c>Money</c>.</summary>
    private static IOperation? ValueOf(ExpressionSyntax expression, SemanticModel? model)
    {
        var value = model?.GetOperation(expression);
        while (value?.Parent is IConversionOperation { IsImplicit: true } conversion && conversion.Syntax == value.Syntax)
            value = conversion;
        return value;
    }

    private static readonly ObjectType Nothing = new(null!, false);

    private static bool IsAutomatic(IPropertySymbol property)
    {
        return property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is
                   PropertyDeclarationSyntax { ExpressionBody: null, AccessorList.Accessors: var accessors } &&
               accessors.All(x => x.Body == null && x.ExpressionBody == null);
    }

    private IReadOnlyList<ObjectType>? SetIn(
        IEnumerable<SyntaxNode> scopes,
        ISymbol variable,
        ExpressionSyntax? initializer,
        Func<SyntaxTree, SemanticModel?> model,
        CallerState caller,
        int depth)
    {
        var values = new List<IOperation>();
        if (initializer != null)
        {
            if (ValueOf(initializer, model(initializer.SyntaxTree)) is not { } value) return null;
            values.Add(value);
        }

        foreach (var scope in scopes)
        foreach (var name in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (name.Identifier.ValueText != variable.Name) continue;

            ExpressionSyntax used = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
            var assignment = used.Parent as AssignmentExpressionSyntax;
            var isPassedByReference = used.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not 0 };
            var isDeconstructed = used.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax { Parent: AssignmentExpressionSyntax } };
            if ((assignment == null || assignment.Left != used) && !isPassedByReference && !isDeconstructed) continue;

            if (model(name.SyntaxTree) is not { } semanticModel) return null;
            // Variables of two methods can share a name, and have no id.
            if (semanticModel.GetSymbolInfo(name).Symbol is not { } symbol ||
                (variable is ILocalSymbol
                    ? !SymbolEqualityComparer.Default.Equals(symbol, variable)
                    : !SymbolIds.Same(symbol, variable)))
                continue;
            if (assignment == null || assignment.Left != used) return null;
            if (ValueOf(assignment.Right, semanticModel) is not { } value) return null;
            values.Add(value);
        }

        return values.All(IsNull) ? null : Either(values, caller, depth);
    }

    /// <summary>The parameter of <c>x => x.Save()</c> in the setup of a mock. The call describes, it doesn't run.</summary>
    private bool IsInMockSetup(IParameterSymbol parameter)
    {
        var lambda = parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
            .Ancestors().OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
        return lambda?.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } &&
               modelOf(call.SyntaxTree)?.GetSymbolInfo(call).Symbol is { } method && IsMockLibrary(method);
    }

    private static bool IsMockLibrary(ISymbol symbol)
    {
        return !SymbolIds.IsInSource(symbol) && MockLibraries.Contains(SymbolIds.RootNamespaceOf(symbol));
    }
}
