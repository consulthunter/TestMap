namespace TestMap.Services.StaticAnalysis.TestDetection;

/// <summary>
/// A test framework, and how its tests are recognized. A test is a method with an attribute that the framework
/// itself looks for, which is a class or an interface and not a name.
/// </summary>
/// <param name="Name">The name in the database, the prompts and the results.</param>
/// <param name="AttributeNamespace">The namespace of the usual attributes.</param>
/// <param name="AttributeTypes">
/// The full names of the classes and interfaces that make an attribute a test attribute. Every attribute that
/// derives from one of them counts.
/// </param>
/// <param name="AttributeNames">The usual names, for a project whose packages didn't load.</param>
/// <param name="Assemblies">The assemblies that hold <paramref name="AttributeTypes"/>.</param>
/// <param name="Packages">The first part of the names of its packages.</param>
/// <param name="PackagesOnTop">Packages of others that bring this framework and test attributes of their own.</param>
internal sealed record TestFramework(
    string Name,
    string AttributeNamespace,
    IReadOnlyList<string> AttributeTypes,
    IReadOnlyList<string> AttributeNames,
    IReadOnlyList<string> Assemblies,
    IReadOnlyList<string> Packages,
    IReadOnlyList<string> PackagesOnTop)
{
    public static TestFramework XUnit { get; } = new(
        "xUnit",
        "Xunit",
        ["Xunit.FactAttribute", "Xunit.v3.IFactAttribute"],
        ["Fact", "Theory"],
        ["xunit.core", "xunit.v3.core"],
        ["xunit"],
        ["FsCheck.Xunit", "Avalonia.Headless.XUnit", "Xunit.StaFact", "Xunit.SkippableFact"]);

    /// <summary>NUnit looks for these two interfaces, so an attribute doesn't have to derive from its own ones.</summary>
    public static TestFramework NUnit { get; } = new(
        "NUnit",
        "NUnit.Framework",
        ["NUnit.Framework.Interfaces.ITestBuilder", "NUnit.Framework.Interfaces.ISimpleTestBuilder"],
        ["Test", "TestCase", "TestCaseSource", "Theory"],
        ["nunit.framework"],
        ["NUnit"],
        ["FsCheck.NUnit", "Avalonia.Headless.NUnit"]);

    public static TestFramework MSTest { get; } = new(
        "MSTest",
        "Microsoft.VisualStudio.TestTools.UnitTesting",
        ["Microsoft.VisualStudio.TestTools.UnitTesting.TestMethodAttribute"],
        ["TestMethod", "DataTestMethod"],
        [
            "MSTest.TestFramework", "Microsoft.VisualStudio.TestPlatform.TestFramework",
            "Microsoft.VisualStudio.QualityTools.UnitTestFramework"
        ],
        ["MSTest"],
        []);

    public static TestFramework TUnit { get; } = new(
        "TUnit",
        "TUnit.Core",
        ["TUnit.Core.BaseTestAttribute"],
        ["Test"],
        ["TUnit.Core"],
        ["TUnit"],
        []);

    public static IReadOnlyList<TestFramework> All { get; } = [XUnit, NUnit, MSTest, TUnit];

    public static TestFramework? FromAttributeType(string fullName)
    {
        return All.FirstOrDefault(x => x.AttributeTypes.Contains(fullName, StringComparer.Ordinal));
    }

    public static TestFramework? FromAssembly(string name)
    {
        return All.FirstOrDefault(x => x.Assemblies.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The framework that a package brings. <c>NUnit</c> and <c>NUnit.Analyzers</c> do, <c>NUnit3TestAdapter</c> doesn't.</summary>
    public static TestFramework? FromPackage(string package)
    {
        return All.FirstOrDefault(x =>
            x.PackagesOnTop.Contains(package, StringComparer.OrdinalIgnoreCase) ||
            x.Packages.Any(name =>
                package.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                package.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)));
    }
}
