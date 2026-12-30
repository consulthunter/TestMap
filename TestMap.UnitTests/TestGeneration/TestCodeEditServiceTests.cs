using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Experiment;
using TestMap.Models.Generation;
using TestMap.Services.TestGeneration.Editing;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.UnitTests.TestGeneration;

public sealed class TestCodeEditServiceTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void AppendTestMethodWithResult_AppendsGeneratedMethodInsideExpectedClass()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "TestMap", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var testFilePath = Path.Combine(tempDirectory, "CalculatorTests.cs");
            File.WriteAllText(
                testFilePath,
                """
                namespace Demo.Tests;

                public sealed class CalculatorTests
                {
                    public void Existing()
                    {
                    }
                }

                public sealed class OtherTests
                {
                }
                """);
            var service = new TestCodeEditService();

            var result = service.AppendTestMethodWithResult(
                CreateContext(testFilePath),
                """
                [Fact]
                public void Add_ReturnsSum()
                {
                    Assert.Equal(3, 1 + 2);
                }
                """);

            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(testFilePath)).GetCompilationUnitRoot();
            var targetClass = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Single(x => x.Identifier.Text == "CalculatorTests");
            var otherClass = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Single(x => x.Identifier.Text == "OtherTests");

            Assert.True(result.Success);
            Assert.Contains(targetClass.Members.OfType<MethodDeclarationSyntax>(), x => x.Identifier.Text == "Add_ReturnsSum");
            Assert.DoesNotContain(otherClass.Members.OfType<MethodDeclarationSyntax>(), x => x.Identifier.Text == "Add_ReturnsSum");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void AppendTestMethodWithResult_ReportsParseFailureForMalformedGeneratedMethod()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "TestMap", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var testFilePath = Path.Combine(tempDirectory, "CalculatorTests.cs");
            File.WriteAllText(
                testFilePath,
                """
                public sealed class CalculatorTests
                {
                }
                """);
            var service = new TestCodeEditService();

            var result = service.AppendTestMethodWithResult(
                CreateContext(testFilePath),
                "this is not a method");

            Assert.False(result.Success);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    /// <summary>Both ways of writing a test into a file take the class that was chosen, not the first with its name.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void InnerTestClassesThatShareAName_TestGoesIntoTheChosenOne()
    {
        var folder = Directory.CreateTempSubdirectory("testmap-edit-");
        try
        {
            var path = Path.Combine(folder.FullName, "Tests.cs");
            File.WriteAllText(path, """
                namespace Demo.Tests;
                public class ReaderTests { public class CalculatorTests { } }
                public class WriterTests { public class CalculatorTests { } }
                """);
            var context = CreateContext(path, "T:Demo.Tests.WriterTests.CalculatorTests");

            Assert.True(new TestCodeEditService().AppendTestMethod(context, "public void Appended() { }"));
            Assert.True(new BasicExtensionPatchApplicationService().Apply(
                context, new BasicExtensionPatch { UsingsToAdd = ["System"], TestMethod = "public void Patched() { }" }).Success);

            var methods = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot()
                .DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Select(x => $"{((ClassDeclarationSyntax)x.Parent!.Parent!).Identifier.Text}.{x.Identifier.Text}");
            Assert.Equal(["WriterTests.Appended", "WriterTests.Patched"], methods);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static CandidateMethodContext CreateContext(string testFilePath, string testClassId = "")
    {
        return new CandidateMethodContext
        {
            Method = new CandidateMethod
            {
                MemberId = 7,
                MethodName = "Add",
                SourceCode = "public int Add(int x, int y) => x + y;",
                Signature = "public int Add(int x, int y)",
                BaselineCoverage = 0.42
            },
            MethodSignature = "public int Add(int x, int y)",
            ContainingClass = "Calculator",
            TestNamespace = "Demo.Tests",
            TestClassName = "CalculatorTests",
            TestClassId = testClassId,
            TestFilePath = testFilePath,
            SourceFilePath = "Calculator.cs",
            SourceLocation = new CandidateSourceLocation
            {
                SourceFilePath = "Calculator.cs",
                StartLine = 1,
                EndLine = 1
            },
            SourceProjectPath = "Demo.csproj",
            TestProjectPath = "Demo.Tests.csproj",
            TargetBuildFramework = "net10.0",
            SolutionFilePath = string.Empty,
            ExampleTest = string.Empty,
            TestClass = string.Empty,
            TestFileContents = string.Empty,
            TestSupportContext = string.Empty,
            TestFramework = "xUnit",
            TestDependencies = "using Xunit;",
            CoverageGapSummary = string.Empty
        };
    }
}
