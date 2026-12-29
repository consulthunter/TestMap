using System.Formats.Tar;
using System.Xml;
using TestMap.Rules;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

public sealed class ContainerResultsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("testmap-container-results-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Unpack_TakesOnlyPlainFilesInsideTheFolder()
    {
        var target = Path.Combine(_root, "target");
        var archive = Archive(
            new PaxTarEntry(TarEntryType.Directory, "coverage/"),
            File("coverage/a.trx", "good"),
            File("coverage/report/b.xml", "good"),
            File("../outside.txt", "bad"),
            File("coverage/../../outside.txt", "bad"),
            File("/outside.txt", "bad"),
            new PaxTarEntry(TarEntryType.SymbolicLink, "coverage/link.trx") { LinkName = "/etc/passwd" },
            new PaxTarEntry(TarEntryType.HardLink, "coverage/hard.trx") { LinkName = "../../outside.txt" });

        Assert.Equal(5, ContainerResults.Unpack(archive, target));

        Assert.Equal(
            ["coverage/a.trx", "coverage/report/b.xml"],
            Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
                .Select(x => Path.GetRelativePath(target, x).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReadTests_TellsApartTheSameNameInTwoAssemblies()
    {
        var path = Path.Combine(_root, "a.trx");
        System.IO.File.WriteAllText(path, Trx(("1", "a.dll", "T(x: 1)", "Passed", "T"), ("2", "b.dll", "T(x: 1)", "Failed", "T")));

        Assert.Equal(
            [
                new FoundTest("a.dll N.C T(x: 1)", "a.dll N.C.T", true, "Passed"),
                new FoundTest("b.dll N.C T(x: 1)", "b.dll N.C.T", true, "Failed")
            ],
            ContainerResults.ReadTests(path));
    }

    /// <summary>A shown name can be any text. The method comes from the definition.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ReadTests_WithAShownNameOfItsOwn_StillKnowsTheMethod()
    {
        var path = Path.Combine(_root, "a.trx");
        System.IO.File.WriteAllText(path, Trx(
            ("1", "a.dll", "adds (quickly) 17", "Passed", "Adds"),
            ("2", "a.dll", "my case 5", "Passed", "my case 5")));

        Assert.Equal(
            [
                new FoundTest("a.dll N.C adds (quickly) 17", "a.dll N.C.Adds", true, "Passed"),
                new FoundTest("a.dll N.C my case 5", "a.dll N.C my case 5", false, "Passed")
            ],
            ContainerResults.ReadTests(path));
    }

    /// <summary>The pairs that the TRX logger makes from the names of xUnit, MSTest and NUnit.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("N.C", "T", "N.C.T")] // xUnit and MSTest, with any arguments
    [InlineData("N.C+Inner", "T", "N.C+Inner.T")]
    [InlineData("N.C`1", "T", "N.C`1.T")]
    [InlineData("N.C", "T(1,2)", "N.C.T")] // NUnit from here on
    [InlineData("N.C", "T<Int32>(1)", "N.C.T<Int32>")]
    [InlineData("N.C", "T(\"a.b) (c\")", "N.C.T")]
    [InlineData("N.C", "T(\"say \\\"x)\\\"\",')')", "N.C.T")]
    [InlineData("N.C(5)", "T(1)", "N.C.T")]
    [InlineData("N.C.T(1", "5)", "N.C.T")] // cut at the dot of 1.5
    [InlineData("N.C", "adds two numbers", null)] // a custom name in place of the method
    [InlineData("N.C", "T(1) again", null)]
    [InlineData("N.C", "case-17", null)]
    [InlineData("N.C", "T(", null)]
    [InlineData("N.C", "T)", null)]
    [InlineData("N.C", "(1)", null)]
    [InlineData("", "T", null)]
    [InlineData("N.C", null, null)]
    public void MethodName_IsReadWithoutArgumentsOrNotAtAll(string className, string? name, string? expected)
    {
        Assert.Equal(expected, TestMethodName.Read(className, name));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("<TestRun>")]
    [InlineData("<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///c:/x\">]><TestRun>&a;</TestRun>")]
    public void ReadTests_OfABrokenOrUnsafeFile_Throws(string content)
    {
        var path = Path.Combine(_root, "a.trx");
        System.IO.File.WriteAllText(path, content);

        Assert.Throws<XmlException>(() => ContainerResults.ReadTests(path));
    }

    internal static string Trx(params (string Id, string Assembly, string Name, string Outcome, string Method)[] tests)
    {
        return "<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><TestDefinitions>" +
               string.Concat(tests.Select(x =>
                   $"<UnitTest id=\"{x.Id}\" storage=\"{x.Assembly}\"><TestMethod className=\"N.C\" name=\"{Xml(x.Method)}\" /></UnitTest>")) +
               "</TestDefinitions><Results>" +
               string.Concat(tests.Select(x =>
                   $"<UnitTestResult testId=\"{x.Id}\" testName=\"{Xml(x.Name)}\" outcome=\"{x.Outcome}\" />")) +
               "</Results></TestRun>";
    }

    private static string Xml(string text)
    {
        return System.Security.SecurityElement.Escape(text);
    }

    internal static PaxTarEntry File(string name, string content)
    {
        return new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content))
        };
    }

    internal static MemoryStream Archive(params PaxTarEntry[] entries)
    {
        var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, true))
        {
            foreach (var entry in entries) writer.WriteEntry(entry);
        }

        stream.Position = 0;
        return stream;
    }
}
