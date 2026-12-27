using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Testing;

namespace TestMap.Services.StaticAnalysis.Assertions;

/// <summary>
/// The kind of each assertion method, for each framework. A method that isn't listed is
/// <see cref="AssertionKind.Unknown"/>.
/// </summary>
internal static class AssertionKindRules
{
    /// <summary>
    /// Assert, ClassicAssert, CollectionAssert and StringAssert of xUnit, NUnit and MSTest. One table is
    /// enough: a name that several of them have means the same in each.
    /// </summary>
    private static readonly Dictionary<string, AssertionKind> Classic = Build(
        (AssertionKind.Existence,
        [
            "Null", "NotNull", "NotEmpty", "IsNull", "IsNotNull", "IsNotEmpty", "IsNotNullOrEmpty",
            "IsNotNullOrWhiteSpace", "AllItemsAreNotNull", "DoesNotThrow", "DoesNotThrowAsync", "Exists",
            "DoesNotExist"
        ]),
        (AssertionKind.Boolean, ["True", "False", "IsTrue", "IsFalse"]),
        (AssertionKind.Value,
        [
            "Equal", "NotEqual", "StrictEqual", "NotStrictEqual", "Same", "NotSame", "Equivalent",
            "EquivalentWithExclusions", "InRange", "NotInRange",
            "AreEqual", "AreNotEqual", "AreSame", "AreNotSame", "AreEquivalent", "AreNotEquivalent",
            "AreEqualIgnoringCase", "AreNotEqualIgnoringCase", "Greater", "GreaterOrEqual", "Less", "LessOrEqual",
            "IsGreaterThan", "IsGreaterThanOrEqualTo", "IsLessThan", "IsLessThanOrEqualTo", "IsInRange",
            "IsPositive", "IsNegative", "Positive", "Negative", "Zero", "NotZero", "IsNaN", "HasCount"
        ]),
        (AssertionKind.Error,
        [
            "Throws", "ThrowsAsync", "ThrowsAny", "ThrowsAnyAsync", "Catch", "CatchAsync", "ThrowsException",
            "ThrowsExceptionAsync", "ThrowsExactly", "ThrowsExactlyAsync"
        ]),
        (AssertionKind.Containment,
        [
            "Contains", "DoesNotContain", "ContainsSingle", "StartsWith", "DoesNotStartWith", "EndsWith",
            "DoesNotEndWith", "Matches", "DoesNotMatch", "MatchesRegex", "DoesNotMatchRegex", "IsMatch", "Single",
            "Empty", "IsEmpty", "All", "AllAsync", "Collection", "CollectionAsync", "Distinct", "Subset",
            "Superset", "ProperSubset", "ProperSuperset", "IsSubsetOf", "IsNotSubsetOf", "IsSupersetOf",
            "IsNotSupersetOf", "AllItemsAreUnique", "IsOrdered"
        ]),
        (AssertionKind.Type,
        [
            "IsType", "IsNotType", "IsAssignableFrom", "IsNotAssignableFrom", "IsAssignableTo",
            "IsNotAssignableTo", "IsInstanceOf", "IsNotInstanceOf", "IsInstanceOfType", "IsNotInstanceOfType",
            "IsExactInstanceOfType", "IsNotExactInstanceOfType", "AllItemsAreInstancesOfType"
        ]));

    /// <summary>FluentAssertions and AwesomeAssertions.</summary>
    private static readonly Dictionary<string, AssertionKind> Fluent = Build(
        (AssertionKind.Existence,
        [
            "BeNull", "NotBeNull", "NotBeEmpty", "NotBeNullOrEmpty", "NotBeNullOrWhiteSpace", "NotHaveValue",
            "NotContainNulls", "Exist", "NotExist", "NotThrow", "NotThrowAsync", "NotThrowAfter",
            "NotThrowAfterAsync", "CompleteWithin", "CompleteWithinAsync", "NotCompleteWithin",
            "NotCompleteWithinAsync"
        ]),
        (AssertionKind.Boolean, 
        [
            "BeTrue", "BeFalse", "NotBeTrue", "NotBeFalse", "Imply", "BeSuccessful", "BeRedirection", "HaveError",
            "HaveClientError", "HaveServerError"
        ]),
        (AssertionKind.Value,
        [
            "Be", "NotBe", "BeEquivalentTo", "NotBeEquivalentTo", "Equal", "NotEqual", "BeSameAs", "NotBeSameAs",
            "AllBe", "AllBeEquivalentTo", "BeOneOf", "WithResult",
            "BeGreaterThan", "BeGreaterThanOrEqualTo", "BeGreaterOrEqualTo", "BeLessThan", "BeLessThanOrEqualTo",
            "BeLessOrEqualTo", "BeInRange", "NotBeInRange", "BeCloseTo", "NotBeCloseTo", "BeApproximately",
            "NotBeApproximately", "BePositive", "BeNegative", "BeNaN", "NotBeNaN", "BeRankedEquallyTo",
            "NotBeRankedEquallyTo",
            "BeAfter", "BeBefore", "BeOnOrAfter", "BeOnOrBefore", "NotBeAfter", "NotBeBefore", "NotBeOnOrAfter",
            "NotBeOnOrBefore", "BeSameDateAs", "NotBeSameDateAs", "BeExactly", "NotBeExactly", "Before",
            "After", "BeIn", "NotBeIn", "HaveYear", "HaveMonth", "HaveDay", "HaveHour",
            "HaveMinute", "HaveSecond", "HaveOffset", "NotHaveYear", "NotHaveMonth", "NotHaveDay", "NotHaveHour",
            "NotHaveMinute", "NotHaveSecond", "NotHaveOffset", "HaveHours", "HaveMinutes", "HaveSeconds",
            "HaveMilliseconds", "NotHaveHours", "NotHaveMinutes", "NotHaveSeconds", "NotHaveMilliseconds",
            "HaveCount", "NotHaveCount", "HaveCountGreaterThan", "HaveCountGreaterThanOrEqualTo",
            "HaveCountGreaterOrEqualTo", "HaveCountLessThan", "HaveCountLessThanOrEqualTo",
            "HaveCountLessOrEqualTo", "HaveSameCount", "HaveSameCountAs", "NotHaveSameCount",
            "NotHaveSameCountAs", "HaveLength", "HaveLengthGreaterThan", "HaveLengthLessThan", "HaveElementAt",
            "HaveSameNameAs", "NotHaveSameNameAs", "HaveSameValueAs", "NotHaveSameValueAs", "HaveValue",
            "HaveStatusCode", "NotHaveStatusCode", "HaveRowCount", "HaveTableCount", "HaveInnerText",
            "HavePosition", "NotHavePosition", "NotHaveLength"
        ]),
        (AssertionKind.Error,
        [
            "Throw", "ThrowAsync", "ThrowExactly", "ThrowExactlyAsync", "ThrowWithinAsync", "WithMessage",
            "WithInnerException", "WithInnerExceptionExactly", "WithParameterName", "Where"
        ]),
        (AssertionKind.Containment,
        [
            "Contain", "NotContain", "ContainAll", "NotContainAll", "ContainAny", "NotContainAny",
            "ContainSingle", "ContainEquivalentOf", "NotContainEquivalentOf", "ContainInOrder",
            "NotContainInOrder", "ContainInConsecutiveOrder", "NotContainInConsecutiveOrder", "ContainKey",
            "ContainKeys", "NotContainKey", "NotContainKeys", "ContainValue", "ContainValues", "NotContainValue",
            "NotContainValues", "ContainMatch", "NotContainMatch", "OnlyContain", "NotOnlyContain", "AllSatisfy",
            "Satisfy", "SatisfyRespectively", "StartWith", "NotStartWith", "StartWithEquivalentOf",
            "NotStartWithEquivalentOf", "EndWith", "NotEndWith", "EndWithEquivalentOf", "NotEndWithEquivalentOf",
            "Match", "NotMatch", "MatchRegex", "NotMatchRegex", "MatchEquivalentOf", "NotMatchEquivalentOf",
            "BeEmpty", "BeNullOrEmpty", "BeNullOrWhiteSpace", "BeSubsetOf", "NotBeSubsetOf", "IntersectWith",
            "NotIntersectWith", "OnlyHaveUniqueItems", "BeInAscendingOrder", "BeInDescendingOrder",
            "NotBeInAscendingOrder", "NotBeInDescendingOrder", "HaveElementPreceding", "HaveElementSucceeding",
            "ThenBeInAscendingOrder", "ThenBeInDescendingOrder", "HaveFlag", "NotHaveFlag", "BeUpperCased",
            "NotBeUpperCased", "BeLowerCased", "NotBeLowerCased", "HaveElement", "HaveElementWithNamespace",
            "HaveElementWithValue", "HaveAttribute", "NotHaveAttribute", "HaveAttributeWithNamespace",
            "HaveAttributeWithValue", "NotHaveAttributeWithValue", "HaveRoot", "HaveColumn", "HaveColumns", "HaveTable",
            "HaveTables"
        ]),
        (AssertionKind.Type,
        [
            "BeOfType", "NotBeOfType", "BeAssignableTo", "NotBeAssignableTo", "AllBeOfType", "AllBeAssignableTo",
            "ContainItemsAssignableTo", "NotContainItemsAssignableTo", "BeDerivedFrom", "NotBeDerivedFrom",
            "Implement", "NotImplement"
        ]));

    private static readonly Dictionary<string, AssertionKind> Shouldly = Build(
        (AssertionKind.Existence,
        [
            "ShouldBeNull", "ShouldNotBeNull", "ShouldNotBeEmpty", "ShouldNotBeNullOrEmpty",
            "ShouldNotBeNullOrWhiteSpace", "ShouldNotThrow", "ShouldNotThrowAsync", "NotThrow", "NotThrowAsync",
            "CompleteIn"
        ]),
        (AssertionKind.Boolean, ["ShouldBeTrue", "ShouldBeFalse"]),
        (AssertionKind.Value,
        [
            "ShouldBe", "ShouldNotBe", "ShouldBeEquivalentTo", "ShouldBeSameAs", "ShouldNotBeSameAs",
            "ShouldBeGreaterThan", "ShouldBeGreaterThanOrEqualTo", "ShouldBeLessThan", "ShouldBeLessThanOrEqualTo",
            "ShouldBeInRange", "ShouldNotBeInRange", "ShouldBePositive", "ShouldBeNegative", "ShouldBeOneOf",
            "ShouldNotBeOneOf"
        ]),
        (AssertionKind.Error, ["ShouldThrow", "ShouldThrowAsync", "Throw", "ThrowAsync"]),
        (AssertionKind.Containment,
        [
            "ShouldContain", "ShouldNotContain", "ShouldContainKey", "ShouldNotContainKey",
            "ShouldContainKeyAndValue", "ShouldNotContainValueForKey", "ShouldContainWithoutWhitespace",
            "ShouldStartWith", "ShouldNotStartWith", "ShouldEndWith", "ShouldNotEndWith", "ShouldMatch",
            "ShouldNotMatch", "ShouldBeEmpty", "ShouldBeNullOrEmpty", "ShouldBeNullOrWhiteSpace", "ShouldAllBe",
            "ShouldBeSubsetOf", "ShouldBeUnique", "ShouldBeInOrder", "ShouldHaveSingleItem", "ShouldHaveFlag",
            "ShouldNotHaveFlag"
        ]),
        (AssertionKind.Type,
        [
            "ShouldBeOfType", "ShouldNotBeOfType", "ShouldBeOfTypes", "ShouldBeAssignableTo",
            "ShouldNotBeAssignableTo"
        ]),
        (AssertionKind.Snapshot, ["ShouldMatchApproved"]));

    /// <summary>What a segment of an NUnit constraint checks, such as EqualTo in Is.Not.EqualTo(3).</summary>
    private static readonly Dictionary<string, AssertionKind> Constraint = Build(
        (AssertionKind.Existence, ["Null", "Exist"]),
        (AssertionKind.Boolean, ["True", "False"]),
        (AssertionKind.Value,
        [
            "EqualTo", "SameAs", "EquivalentTo", "GreaterThan", "GreaterThanOrEqualTo", "AtLeast", "LessThan",
            "LessThanOrEqualTo", "AtMost", "InRange", "Zero", "Positive", "Negative", "NaN", "Default", "Count",
            "Length", "SamePath", "SamePathOrUnder", "AnyOf"
        ]),
        (AssertionKind.Containment,
        [
            "Empty", "WhiteSpace", "Contain", "Contains", "ContainKey", "ContainValue", "StartWith", "StartsWith",
            "StartingWith", "EndWith", "EndsWith", "EndingWith", "Match", "Matches", "Matching", "Containing",
            "Member", "Some", "All", "None", "One", "Exactly", "Unique", "Ordered", "SubsetOf", "SupersetOf",
            "SubPathOf", "SubPath"
        ]),
        (AssertionKind.Type,
            ["TypeOf", "InstanceOf", "InstanceOfType", "AssignableFrom", "AssignableTo"]));

    /// <summary>
    /// Methods of an assertion class that check nothing themselves: they group other assertions, or end a
    /// test. What stands inside a group counts.
    /// </summary>
    private static readonly HashSet<string> ClassicWithoutCheck =
    [
        "Multiple", "MultipleAsync", "EnterMultipleScope", "Scope", "Pass", "Ignore", "Inconclusive", "Warn",
        "Skip", "SkipWhen", "SkipUnless", "ReplaceNullChars"
    ];

    /// <summary>Comparing with null, true or false checks no more than NotNull or True do.</summary>
    private static readonly HashSet<string> Equality =
    [
        "Equal", "NotEqual", "StrictEqual", "NotStrictEqual", "Same", "NotSame", "AreEqual", "AreNotEqual",
        "AreSame", "AreNotSame", "Be", "NotBe", "BeSameAs", "NotBeSameAs", "BeEquivalentTo", "Equivalent",
        "ShouldBe", "ShouldNotBe", "ShouldBeSameAs", "ShouldNotBeSameAs", "ShouldBeEquivalentTo", "EqualTo",
        "SameAs"
    ];

    /// <summary>When one constraint checks several things, the assertion gets the first of these it has.</summary>
    private static readonly AssertionKind[] StrongestFirst =
    [
        AssertionKind.Value, AssertionKind.Error, AssertionKind.Containment, AssertionKind.Type,
        AssertionKind.Boolean, AssertionKind.Existence
    ];

    public static bool IsClassicWithoutCheck(string methodName) => ClassicWithoutCheck.Contains(methodName);

    public static AssertionKind ForClassic(
        string methodName,
        InvocationExpressionSyntax invocation,
        IMethodSymbol? method)
    {
        return methodName is "That" or "ThatAsync"
            ? ForNUnitThat(invocation, method)
            : AdjustForLiterals(methodName, Classic.GetValueOrDefault(methodName), invocation.ArgumentList);
    }

    public static AssertionKind ForFluent(string methodName, InvocationExpressionSyntax invocation)
    {
        // HaveValue() asks whether a nullable has one; HaveValue(3) compares an enum's.
        if (methodName == "HaveValue" && invocation.ArgumentList.Arguments.Count == 0)
            return AssertionKind.Existence;

        return AdjustForLiterals(methodName, Fluent.GetValueOrDefault(methodName), invocation.ArgumentList);
    }

    public static AssertionKind ForShouldly(string methodName, InvocationExpressionSyntax invocation)
    {
        return AdjustForLiterals(methodName, Shouldly.GetValueOrDefault(methodName), invocation.ArgumentList);
    }

    /// <summary>
    /// Assert.That(condition) checks a condition; Assert.That(actual, constraint) checks what the constraint
    /// says.
    /// </summary>
    private static AssertionKind ForNUnitThat(InvocationExpressionSyntax invocation, IMethodSymbol? method)
    {
        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.Count == 0) return AssertionKind.Unknown;
        if (arguments.Count == 1 || TakesMessage(arguments[1].Expression, method)) return AssertionKind.Boolean;

        return ForConstraint(arguments[1].Expression);
    }

    private static bool TakesMessage(ExpressionSyntax second, IMethodSymbol? method)
    {
        if (method is { Parameters.Length: > 1 })
        {
            var type = method.Parameters[1].Type;
            return type.SpecialType == SpecialType.System_String ||
                   type.Name is "NUnitString" or "FormattableString" or "Func";
        }

        return second is InterpolatedStringExpressionSyntax or LambdaExpressionSyntax ||
               second.IsKind(SyntaxKind.StringLiteralExpression);
    }

    private static AssertionKind ForConstraint(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return ForConstraint(parenthesized.Expression);
            case BinaryExpressionSyntax binary:
                return Strongest([ForConstraint(binary.Left), ForConstraint(binary.Right)]);
        }

        var parts = ReadChain(expression);
        if (parts.Count < 2) return AssertionKind.Unknown;

        var root = parts[0].Name;
        if (root == "Throws")
            return parts.Any(part => part.Name == "Nothing") ? AssertionKind.Existence : AssertionKind.Error;
        if (root == "Contains") return AssertionKind.Containment;
        if (root is not ("Is" or "Does" or "Has")) return AssertionKind.Unknown;

        // Has.Some.EqualTo(3) asks whether 3 is in the collection.
        if (parts.Any(part => part.Name is "Some" or "All" or "None" or "One" or "Exactly" or "Member"))
            return AssertionKind.Containment;

        var kinds = new List<AssertionKind>();
        var negated = false;
        foreach (var (name, arguments) in parts.Skip(1))
        {
            if (name is "And" or "Or" or "With")
            {
                negated = false;
                continue;
            }

            if (name is "Not" or "No")
            {
                negated = true;
                continue;
            }

            kinds.Add(name == "Empty" && negated
                ? AssertionKind.Existence
                : AdjustForLiterals(name, Constraint.GetValueOrDefault(name), arguments));
        }

        var kind = Strongest(kinds);
        // Has.Property("Name") alone asks whether the property is there.
        return kind == AssertionKind.Unknown && root == "Has" && parts[1].Name == "Property"
            ? AssertionKind.Existence
            : kind;
    }

    /// <summary>Reads Is.Not.EqualTo(3) as Is, Not, EqualTo(3).</summary>
    private static List<(string Name, ArgumentListSyntax? Arguments)> ReadChain(ExpressionSyntax expression)
    {
        var parts = new List<(string, ArgumentListSyntax?)>();
        ArgumentListSyntax? arguments = null;
        ExpressionSyntax? current = expression;
        while (current != null)
            switch (current)
            {
                case InvocationExpressionSyntax invocation:
                    arguments = invocation.ArgumentList;
                    current = invocation.Expression;
                    break;
                case MemberAccessExpressionSyntax member:
                    parts.Add((member.Name.Identifier.Text, arguments));
                    arguments = null;
                    // NUnit.Framework.Is.EqualTo(3) starts at Is.
                    current = member.Name.Identifier.Text is "Is" or "Does" or "Has" or "Throws"
                        ? null
                        : member.Expression;
                    break;
                case SimpleNameSyntax name:
                    parts.Add((name.Identifier.Text, arguments));
                    current = null;
                    break;
                default:
                    current = null;
                    break;
            }

        parts.Reverse();
        return parts;
    }

    private static AssertionKind AdjustForLiterals(
        string methodName,
        AssertionKind kind,
        ArgumentListSyntax? arguments)
    {
        if (kind != AssertionKind.Value || arguments == null || !Equality.Contains(methodName)) return kind;

        // The first two arguments are the values; what follows is a message, a comparer or a tolerance.
        foreach (var argument in arguments.Arguments.Take(2))
            switch (WithoutCasts(argument.Expression).Kind())
            {
                case SyntaxKind.NullLiteralExpression:
                    return AssertionKind.Existence;
                case SyntaxKind.TrueLiteralExpression:
                case SyntaxKind.FalseLiteralExpression:
                    return AssertionKind.Boolean;
            }

        return kind;
    }

    private static ExpressionSyntax WithoutCasts(ExpressionSyntax expression)
    {
        while (true)
            switch (expression)
            {
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    break;
                default:
                    return expression;
            }
    }

    private static AssertionKind Strongest(IReadOnlyCollection<AssertionKind> kinds)
    {
        return StrongestFirst.FirstOrDefault(kinds.Contains);
    }

    private static Dictionary<string, AssertionKind> Build(
        params (AssertionKind Kind, string[] Methods)[] groups)
    {
        return groups
            .SelectMany(group => group.Methods.Select(method => (method, group.Kind)))
            .ToDictionary(entry => entry.method, entry => entry.Kind, StringComparer.Ordinal);
    }
}
