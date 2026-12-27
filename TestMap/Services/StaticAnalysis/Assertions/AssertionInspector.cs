using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Testing;

namespace TestMap.Services.StaticAnalysis.Assertions;

/// <summary>
/// Looks at what a recognized assertion is given. Assert.True(a == b) compares a value, Assert.True(true)
/// can't fail, and Assert.Fail() in a try expects an error.
/// </summary>
internal static class AssertionInspector
{
    private static readonly AssertionCounts AlwaysTrue = new() { AlwaysTrue = 1 };

    public static AssertionCounts Inspect(InvocationExpressionSyntax invocation, AssertionPatternMatch match)
    {
        if (match.Kind is AssertionKind.Mock or AssertionKind.Snapshot || match.Framework == "Project")
            return AssertionCounts.One(match.Kind);

        var name = match.MethodName;
        if (name == "Fail") return Fail(invocation);

        var actual = FindActual(invocation, name);
        var arguments = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
        return match.Kind switch
        {
            AssertionKind.Boolean => InspectBoolean(invocation, name, actual, arguments),
            AssertionKind.Value => InspectValue(invocation, name, actual, arguments),
            _ => AssertionCounts.One(match.Kind)
        };
    }

    /// <summary>What a condition checks when an assertion says that it is true or false.</summary>
    public static AssertionKind InspectCondition(ExpressionSyntax expression)
    {
        expression = Simplify(expression);
        switch (expression)
        {
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                return InspectCondition(not.Operand);
            case AwaitExpressionSyntax awaited:
                return InspectCondition(awaited.Expression);
            case BinaryExpressionSyntax binary:
                return InspectBinary(binary);
            case IsPatternExpressionSyntax isPattern:
                return InspectPattern(isPattern.Pattern);
            case InvocationExpressionSyntax call:
                return InspectCall(call);
            case MemberAccessExpressionSyntax { Name.Identifier.Text: "HasValue" }:
                return AssertionKind.Existence;
            default:
                return AssertionKind.Boolean;
        }
    }

    private static AssertionCounts InspectBoolean(
        InvocationExpressionSyntax invocation,
        string name,
        ExpressionSyntax? actual,
        IReadOnlyList<ExpressionSyntax> arguments)
    {
        ExpressionSyntax? condition;
        bool expected;
        if (name is "True" or "IsTrue" or "False" or "IsFalse")
        {
            condition = arguments.FirstOrDefault();
            expected = name.EndsWith("True", StringComparison.Ordinal);
        }
        else if (name.StartsWith("That", StringComparison.Ordinal))
        {
            condition = arguments.FirstOrDefault();
            // Is.True, Is.Not.False and Is.EqualTo(true) all expect true.
            var constraint = arguments.Count > 1 ? arguments[1].ToString() : string.Empty;
            expected = constraint.Contains("False") || constraint.Contains("EqualTo(false)")
                ? constraint.Contains(".Not.")
                : !constraint.Contains(".Not.");
        }
        else if (actual != null)
        {
            // flag.Should().BeTrue(), flag.ShouldBeFalse(), flag.Should().Be(true)
            condition = actual;
            expected = arguments.Count > 0 && ReadLiteral(arguments[0]) is bool value
                ? value
                : !name.Contains("False", StringComparison.Ordinal);
            if (name.Contains("Not", StringComparison.Ordinal)) expected = !expected;
        }
        else
        {
            // Assert.Equal(true, flag), with the literal on either side
            var literal = arguments.Take(2).FirstOrDefault(argument => ReadLiteral(argument) is bool);
            condition = arguments.Take(2).FirstOrDefault(argument => argument != literal);
            expected = literal != null && ReadLiteral(literal) is true;
            if (name.Contains("Not", StringComparison.Ordinal)) expected = !expected;
        }

        if (condition == null) return AssertionCounts.One(AssertionKind.Boolean);
        if (ReadLiteral(condition) is bool constant) return constant == expected ? AlwaysTrue : Fail(invocation);

        return AssertionCounts.One(InspectCondition(condition));
    }

    private static AssertionCounts InspectValue(
        InvocationExpressionSyntax invocation,
        string name,
        ExpressionSyntax? actual,
        IReadOnlyList<ExpressionSyntax> arguments)
    {
        // Only a comparison of two literals is certain: a constant with a name may come from the code under test.
        object? left;
        object? right;
        var negated = name.Contains("Not", StringComparison.Ordinal);
        if (name.StartsWith("That", StringComparison.Ordinal))
        {
            if (arguments.Count < 2 ||
                Simplify(arguments[1]) is not InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "EqualTo" } equalTo
                } constraint)
                return AssertionCounts.One(AssertionKind.Value);
            left = ReadLiteral(arguments[0]);
            right = constraint.ArgumentList.Arguments.Count > 0
                ? ReadLiteral(constraint.ArgumentList.Arguments[0].Expression)
                : null;
            negated = equalTo.Expression.ToString().EndsWith("Not", StringComparison.Ordinal);
        }
        else if (name is "Equal" or "NotEqual" or "AreEqual" or "AreNotEqual" or "Be" or "NotBe" or "ShouldBe"
                 or "ShouldNotBe")
        {
            left = ReadLiteral(actual ?? arguments.ElementAtOrDefault(0));
            right = ReadLiteral(arguments.ElementAtOrDefault(actual == null ? 1 : 0));
        }
        else
        {
            return AssertionCounts.One(AssertionKind.Value);
        }

        if (left == null || right == null) return AssertionCounts.One(AssertionKind.Value);
        return left.Equals(right) != negated ? AlwaysTrue : Fail(invocation);
    }

    /// <summary>
    /// Assert.Fail() after the call in a try says that the call has to throw. Anywhere else, what is checked
    /// depends on the code around it.
    /// </summary>
    private static AssertionCounts Fail(InvocationExpressionSyntax invocation)
    {
        foreach (var ancestor in invocation.Ancestors())
            switch (ancestor)
            {
                case CatchClauseSyntax or FinallyClauseSyntax:
                    return AssertionCounts.One(AssertionKind.Unknown);
                case TryStatementSyntax { Catches.Count: > 0 }:
                    return AssertionCounts.One(AssertionKind.Error);
                case MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax
                    or IfStatementSyntax:
                    return AssertionCounts.One(AssertionKind.Unknown);
            }

        return AssertionCounts.One(AssertionKind.Unknown);
    }

    private static AssertionKind InspectBinary(BinaryExpressionSyntax binary)
    {
        switch (binary.Kind())
        {
            case SyntaxKind.LogicalAndExpression:
            case SyntaxKind.LogicalOrExpression:
                return AssertionKindRules.Strongest([InspectCondition(binary.Left), InspectCondition(binary.Right)]);
            case SyntaxKind.IsExpression:
                return AssertionKind.Type;
            case SyntaxKind.EqualsExpression:
            case SyntaxKind.NotEqualsExpression:
                if (IsNull(binary.Left) || IsNull(binary.Right)) return AssertionKind.Existence;
                if (ReadLiteral(binary.Left) is bool) return InspectCondition(binary.Right);
                return ReadLiteral(binary.Right) is bool ? InspectCondition(binary.Left) : AssertionKind.Value;
            case SyntaxKind.LessThanExpression:
            case SyntaxKind.LessThanOrEqualExpression:
            case SyntaxKind.GreaterThanExpression:
            case SyntaxKind.GreaterThanOrEqualExpression:
                return AssertionKind.Value;
            default:
                return AssertionKind.Boolean;
        }
    }

    private static AssertionKind InspectPattern(PatternSyntax pattern)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax parenthesized:
                return InspectPattern(parenthesized.Pattern);
            case UnaryPatternSyntax not:
                return InspectPattern(not.Pattern);
            case BinaryPatternSyntax binary:
                return AssertionKindRules.Strongest([InspectPattern(binary.Left), InspectPattern(binary.Right)]);
            case ConstantPatternSyntax constant when IsNull(constant.Expression):
                return AssertionKind.Existence;
            case ConstantPatternSyntax constant when ReadLiteral(constant.Expression) is bool:
                return AssertionKind.Boolean;
            // "x is Name" reads as a constant until it binds, and is a type far more often.
            case ConstantPatternSyntax { Expression: NameSyntax }:
            case DeclarationPatternSyntax:
            case TypePatternSyntax:
                return AssertionKind.Type;
            case ConstantPatternSyntax:
            case RelationalPatternSyntax:
                return AssertionKind.Value;
            case RecursivePatternSyntax recursive:
                var inner = recursive.PropertyPatternClause?.Subpatterns
                    .Select(subpattern => InspectPattern(subpattern.Pattern))
                    .ToList() ?? [];
                if (recursive.Type != null) inner.Add(AssertionKind.Type);
                return inner.Count == 0 ? AssertionKind.Existence : AssertionKindRules.Strongest(inner);
            case ListPatternSyntax:
                return AssertionKind.Containment;
            default:
                return AssertionKind.Boolean;
        }
    }

    private static AssertionKind InspectCall(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        switch (CSharpAnalysisRules.ExtractInvocationMethodName(call))
        {
            case "Equals":
            case "ReferenceEquals":
                return arguments.Any(argument => IsNull(argument.Expression))
                    ? AssertionKind.Existence
                    : AssertionKind.Value;
            case "SequenceEqual":
            case "SetEquals":
                return AssertionKind.Value;
            // list.Any() asks whether there is something, list.Any(x => x > 3) whether it holds such an item.
            case "Any":
                return arguments.Count == 0 ? AssertionKind.Existence : AssertionKind.Containment;
            case "Contains":
            case "ContainsKey":
            case "ContainsValue":
            case "StartsWith":
            case "EndsWith":
            case "All":
            case "TrueForAll":
            case "IsMatch":
            case "IsSubsetOf":
            case "IsSupersetOf":
            case "IsProperSubsetOf":
            case "IsProperSupersetOf":
            case "Overlaps":
                return AssertionKind.Containment;
            // File.Exists(path), but list.Exists(x => x > 3)
            case "Exists":
                return arguments is [{ Expression: LambdaExpressionSyntax }]
                    ? AssertionKind.Containment
                    : AssertionKind.Existence;
            case "IsNullOrEmpty":
            case "IsNullOrWhiteSpace":
                return AssertionKind.Existence;
            case "IsInstanceOfType":
            case "IsAssignableFrom":
            case "IsAssignableTo":
            case "IsSubclassOf":
                return AssertionKind.Type;
            default:
                return AssertionKind.Boolean;
        }
    }

    /// <summary>The x of x.Should().Be(3) and x.ShouldBe(3); null for Assert.Equal(3, x).</summary>
    private static ExpressionSyntax? FindActual(InvocationExpressionSyntax invocation, string name)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax member) return null;
        if (name.StartsWith("Should", StringComparison.Ordinal)) return member.Expression;

        for (ExpressionSyntax? current = member.Expression; current != null;)
            switch (current)
            {
                case InvocationExpressionSyntax call
                    when CSharpAnalysisRules.ExtractInvocationMethodName(call) == "Should":
                    return (call.Expression as MemberAccessExpressionSyntax)?.Expression;
                case InvocationExpressionSyntax call:
                    current = call.Expression;
                    break;
                case MemberAccessExpressionSyntax access:
                    current = access.Expression;
                    break;
                default:
                    return null;
            }

        return null;
    }

    private static bool IsNull(ExpressionSyntax expression)
    {
        return Simplify(expression).IsKind(SyntaxKind.NullLiteralExpression);
    }

    private static object? ReadLiteral(ExpressionSyntax? expression)
    {
        return expression == null ? null : (Simplify(expression) as LiteralExpressionSyntax)?.Token.Value;
    }

    private static ExpressionSyntax Simplify(ExpressionSyntax expression)
    {
        while (true)
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    break;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    break;
                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } sure:
                    expression = sure.Operand;
                    break;
                default:
                    return expression;
            }
    }
}
