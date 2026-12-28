using System.Formats.Tar;
using System.Xml;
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
        System.IO.File.WriteAllText(path, Trx(("1", "a.dll", "T(x: 1)", "Passed"), ("2", "b.dll", "T(x: 1)", "Failed")));

        Assert.Equal(
            [new FoundTest("a.dll N.C T(x: 1)", "Passed"), new FoundTest("b.dll N.C T(x: 1)", "Failed")],
            ContainerResults.ReadTests(path));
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

    internal static string Trx(params (string Id, string Assembly, string Name, string Outcome)[] tests)
    {
        return "<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><TestDefinitions>" +
               string.Concat(tests.Select(x =>
                   $"<UnitTest id=\"{x.Id}\" storage=\"{x.Assembly}\"><TestMethod className=\"N.C\" name=\"T\" /></UnitTest>")) +
               "</TestDefinitions><Results>" +
               string.Concat(tests.Select(x =>
                   $"<UnitTestResult testId=\"{x.Id}\" testName=\"{x.Name}\" outcome=\"{x.Outcome}\" />")) +
               "</Results></TestRun>";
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
