using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace TestMap.UnitTests.StaticAnalysis.TestDetection;

/// <summary>
/// Small stand-ins for the assemblies of the test frameworks: the same assembly names, namespaces, classes and base types,
/// so that no package has to be downloaded for these tests.
/// </summary>
internal static class FrameworkAssemblies
{
    private static readonly ConcurrentDictionary<string, MetadataReference> Built = new();

    private static MetadataReference Runtime { get; } = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

    public static MetadataReference XUnit => Build("xunit.core", """
        namespace Xunit;
        public class FactAttribute : System.Attribute { public string Skip { get; set; } }
        public class TheoryAttribute : FactAttribute { }
        public class InlineDataAttribute : System.Attribute { public InlineDataAttribute(params object[] data) { } }
        """);

    public static MetadataReference XUnit3 => Build("xunit.v3.core", """
        namespace Xunit.v3 { public interface IFactAttribute { } public interface ITheoryAttribute : IFactAttribute { } }
        namespace Xunit
        {
            public class FactAttribute : System.Attribute, v3.IFactAttribute { }
            public class TheoryAttribute : FactAttribute, v3.ITheoryAttribute { }
        }
        """);

    public static MetadataReference NUnit => Build("nunit.framework", """
        namespace NUnit.Framework.Interfaces { public interface ITestBuilder { } public interface ISimpleTestBuilder { } }
        namespace NUnit.Framework
        {
            public abstract class NUnitAttribute : System.Attribute { }
            public class TestAttribute : NUnitAttribute, Interfaces.ISimpleTestBuilder { }
            public class TestCaseAttribute : NUnitAttribute, Interfaces.ITestBuilder { public TestCaseAttribute(params object[] data) { } }
            public abstract class CombiningStrategyAttribute : NUnitAttribute, Interfaces.ITestBuilder { }
            public class TheoryAttribute : CombiningStrategyAttribute { }
            public class SetUpAttribute : NUnitAttribute { }
        }
        """);

    public static MetadataReference MSTest => Build("MSTest.TestFramework", """
        namespace Microsoft.VisualStudio.TestTools.UnitTesting;
        public class TestClassAttribute : System.Attribute { }
        public class TestMethodAttribute : System.Attribute { }
        public class DataTestMethodAttribute : TestMethodAttribute { }
        public class DataSourceAttribute : System.Attribute { }
        """);

    public static MetadataReference TUnit => Build("TUnit.Core", """
        namespace TUnit.Core;
        public abstract class BaseTestAttribute : System.Attribute { }
        public class TestAttribute : BaseTestAttribute { }
        """);

    public static CSharpCompilation Compile(string source, params MetadataReference[] references)
    {
        return CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText(source)],
            [Runtime, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>A project whose code is one file.</summary>
    public static Project CreateProject(string projectPath, string source, params MetadataReference[] references)
    {
        var id = ProjectId.CreateNewId();
        var name = Path.GetFileNameWithoutExtension(projectPath);
        var file = Path.Combine(Path.GetDirectoryName(projectPath)!, "Code.cs");
        return new AdhocWorkspace().CurrentSolution
            .AddProject(ProjectInfo.Create(
                id, VersionStamp.Create(), name, name, LanguageNames.CSharp, projectPath,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                metadataReferences: [Runtime, .. references]))
            .AddDocument(DocumentId.CreateNewId(id), "Code.cs", SourceText.From(source), filePath: file)
            .GetProject(id)!;
    }

    private static MetadataReference Build(string name, string source)
    {
        return Built.GetOrAdd(name, _ =>
        {
            var compilation = CSharpCompilation.Create(
                name,
                [CSharpSyntaxTree.ParseText(source)],
                [Runtime],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var assembly = new MemoryStream();
            var result = compilation.Emit(assembly);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return MetadataReference.CreateFromImage(assembly.ToArray(), filePath: $"/packages/{name}.dll");
        });
    }
}
