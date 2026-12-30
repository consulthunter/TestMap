using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestMap.Services.StaticAnalysis.Calls;

/// <summary>The places in code that call a method, or pass one on for others to call.</summary>
internal static class CallSites
{
    public static IEnumerable<SyntaxNode> In(SyntaxNode code)
    {
        return code.DescendantNodesAndSelf().Where(node =>
            node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax ||
            (node is SimpleNameSyntax name && IsPassedOn(name)));
    }

    /// <summary>The static fields and properties that the code reads.</summary>
    public static IEnumerable<ISymbol> StaticValuesIn(SyntaxNode code, SemanticModel model)
    {
        return code.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Where(x => x.Parent is not InvocationExpressionSyntax && !IsOnlyNamed(x))
            .Select(x => model.GetSymbolInfo(x).Symbol)
            .Where(x => x is IFieldSymbol { IsStatic: true, IsConst: false } or IPropertySymbol { IsStatic: true })
            .Distinct(SymbolEqualityComparer.Default)
            .OfType<ISymbol>();
    }

    /// <summary>The method as the call names it, with its type arguments, or null when it isn't known.</summary>
    public static IMethodSymbol? MethodOf(SyntaxNode node, SemanticModel model)
    {
        var info = model.GetSymbolInfo(node);
        if (info.Symbol != null) return info.Symbol as IMethodSymbol;

        // A name that is no call can be anything. Only a call with a mistake in it still names its method.
        return node is SimpleNameSyntax && info.CandidateSymbols.Length != 1
            ? null
            : info.CandidateSymbols.FirstOrDefault() as IMethodSymbol;
    }

    /// <summary>The code of the object that the method is called on, or null when it is the object itself.</summary>
    public static ExpressionSyntax? ReceiverOf(SyntaxNode node)
    {
        var called = node is InvocationExpressionSyntax invocation ? invocation.Expression : node;
        return called switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            MemberBindingExpressionSyntax binding => ConditionalReceiverOf(binding),
            SimpleNameSyntax { Parent: MemberAccessExpressionSyntax access } name when access.Name == name =>
                access.Expression,
            _ => null
        };
    }

    private static ExpressionSyntax? ConditionalReceiverOf(SyntaxNode node)
    {
        return node.Ancestors()
            .OfType<ConditionalAccessExpressionSyntax>()
            .FirstOrDefault(x => x.WhenNotNull.Span.Contains(node.Span))
            ?.Expression;
    }

    /// <summary><c>nameof</c> reads nothing. In an attribute it names the data that the framework gives the test.</summary>
    private static bool IsOnlyNamed(SyntaxNode name)
    {
        return name.Ancestors()
            .TakeWhile(x => x is not (StatementSyntax or MemberDeclarationSyntax))
            .Any(x => IsNameOf(x) && !x.Ancestors().OfType<AttributeSyntax>().Any());
    }

    private static bool IsNameOf(SyntaxNode? node)
    {
        return node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } };
    }

    private static bool IsPassedOn(SimpleNameSyntax name)
    {
        ExpressionSyntax value = name.Parent is MemberAccessExpressionSyntax access && access.Name == name
            ? access
            : name;
        while (value.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            value = (ExpressionSyntax)value.Parent;

        return value.Parent switch
        {
            ArgumentSyntax argument => !IsNameOf(argument.Parent?.Parent),
            AssignmentExpressionSyntax assignment =>
                assignment.Right == value && !assignment.IsKind(SyntaxKind.SubtractAssignmentExpression),
            ConditionalExpressionSyntax conditional => conditional.Condition != value,
            BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.CoalesceExpression),
            EqualsValueClauseSyntax or ReturnStatementSyntax or YieldStatementSyntax or ArrowExpressionClauseSyntax
                or InitializerExpressionSyntax or ExpressionElementSyntax or LambdaExpressionSyntax => true,
            _ => false
        };
    }
}
