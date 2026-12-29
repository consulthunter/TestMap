using Microsoft.CodeAnalysis;
using TestMap.Models.Code;
using TestMap.Services.StaticAnalysis.TestDetection;

namespace TestMap.Rules;

/// <summary>Which members are tests, and which framework each belongs to.</summary>
internal static class TestRules
{
    /// <param name="projectFrameworks">
    /// The frameworks that the finished project uses. They only decide between frameworks that share an attribute's name.
    /// </param>
    [Rule(RuleGroup.Tests, 1, "test", "Which methods are tests, and of which framework?",
        Steps =
        [
            "**By class.** The compiler finds the class of an attribute. It is a test when that class, or one it derives " +
            "from, is `Xunit.FactAttribute` (xUnit), `TestMethodAttribute` (MSTest) or `TUnit.Core.BaseTestAttribute` " +
            "(TUnit), or when it implements `ITestBuilder` or `ISimpleTestBuilder` (NUnit) or `Xunit.v3.IFactAttribute` " +
            "(xUnit). These are the classes that the frameworks themselves look for.",
            "**By name**, only when the compiler can't find that class, or one it derives from, because the project's " +
            "packages didn't load: `Fact` and `Theory` are xUnit, `Test`, `TestCase`, `TestCaseSource` and `Theory` are " +
            "NUnit, `TestMethod` and `DataTestMethod` are MSTest, and `Test` is TUnit.",
            "Of several frameworks with that name, the namespace written before it decides, then the frameworks that the " +
            "project uses. When they leave more than one, it is a test whose framework is empty.",
            "Otherwise it isn't a test."
        ],
        Notes =
        [
            "Each method is decided by itself. A class gets the framework that most of its tests have.",
            "A project's own attribute counts when it derives from one of these. So do packages that build on a framework, " +
            "such as FsCheck, Avalonia and SkippableFact.",
            "Not found: tests without an attribute (Fixie, Machine.Specifications), in F# or Visual Basic, and in code that " +
            "is only written during the build."
        ],
        Recorded = "`members`: `is_test_member`, `test_framework`, `test_detection` (`type` or `name`) and `test_detection_reason`")]
    public static DetectedTest Detect(ISymbol member, IReadOnlyCollection<string> projectFrameworks)
    {
        TestAttribute? missing = null;
        foreach (var attribute in TestAttributeReader.Read(member))
        {
            if (attribute.Known is { } framework)
                return new DetectedTest(true, framework.Name, TestDetectionSource.Type, attribute.Path + ".");
            if (attribute.MissingName is { } name && WithName(name, attribute.IsQualified).Count > 0) missing ??= attribute;
        }

        return missing == null ? DetectedTest.None : DetectByName(missing, projectFrameworks);
    }

    private static DetectedTest DetectByName(TestAttribute attribute, IReadOnlyCollection<string> projectFrameworks)
    {
        var sameName = WithName(attribute.MissingName!, attribute.IsQualified);
        var used = sameName.Where(x => projectFrameworks.Contains(x.Name)).ToList();
        var chosen = sameName.Count == 1 ? sameName[0] : used.Count == 1 ? used[0] : null;
        var why = $"[{attribute.MissingName}] was compared by name, because the compiler didn't find its class";
        if (chosen != null) return new DetectedTest(true, chosen.Name, TestDetectionSource.Name, $"{why}.");

        var names = string.Join(" and ", (used.Count > 1 ? used : sameName).Select(x => x.Name));
        return new DetectedTest(
            true,
            string.Empty,
            TestDetectionSource.Name,
            used.Count > 1
                ? $"{why}. The framework is unknown: {names} have that name, and the project uses them all."
                : $"{why}. The framework is unknown: {names} have that name, and the project names neither.");
    }

    /// <summary>The frameworks with this attribute. A name with a namespace has to be in the framework's own.</summary>
    private static List<TestFramework> WithName(string name, bool isQualified)
    {
        var dot = name.LastIndexOf('.');
        return TestFramework.All
            .Where(x => x.AttributeNames.Contains(name[(dot + 1)..], StringComparer.Ordinal))
            .Where(x => !isQualified || $".{x.AttributeNamespace}".EndsWith($".{name[..dot]}", StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>The framework that most tests of a class have. Of equals the first in the alphabet, so it is always the same one.</summary>
    public static string FrameworkOfClass(IEnumerable<DetectedTest> tests)
    {
        return tests
            .Where(x => x.Framework.Length > 0)
            .GroupBy(x => x.Framework)
            .OrderByDescending(x => x.Count())
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .FirstOrDefault()?.Key ?? string.Empty;
    }
}
