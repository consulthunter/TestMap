using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Experiment;

namespace TestMap.UnitTests.TestGeneration;

public sealed class TargetMemberDescriptorExtensionsTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void ToTargetMemberDescriptor_UsesQualifiedTypeIdentityInsteadOfClassSource()
    {
        var candidate = new CandidateMethod
        {
            MemberId = 14,
            MethodName = "RemoveStudent",
            Signature = "public void RemoveStudent(TextReader reader, TextWriter writer)"
        };
        var context = new CandidateMethodContext
        {
            Method = candidate,
            MethodSignature = candidate.Signature,
            ContainingClass = "public class StudentList { /* source context */ }",
            ContainingType = "TestMap_Example.StudentList",
            TestNamespace = "TestMap_Example.Tests",
            TestClassName = "StudentListTest",
            TestFilePath = "tests/StudentListTest.cs",
            SourceFilePath = "src/StudentList.cs",
            SourceLocation = new CandidateSourceLocation
            {
                SourceFilePath = "src/StudentList.cs",
                StartLine = 82,
                EndLine = 95
            },
            SourceProjectPath = "src/TestMap_Example.csproj",
            TestProjectPath = "tests/TestMap_Example.Tests.csproj",
            TargetBuildFramework = "net10.0",
            SolutionFilePath = "TestMap_Example.sln",
            ExampleTest = string.Empty,
            TestClass = string.Empty,
            TestFileContents = string.Empty,
            TestSupportContext = string.Empty,
            TestFramework = "xUnit",
            TestDependencies = string.Empty,
            CoverageGapSummary = string.Empty
        };

        var descriptor = context.ToTargetMemberDescriptor();

        Assert.Equal("TestMap_Example.StudentList", descriptor.ContainingType);
        Assert.DoesNotContain("public class", descriptor.ContainingType);
    }
}
