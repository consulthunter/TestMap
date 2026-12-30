using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.StaticAnalysis;

/// <summary>Which methods a test is linked to, from code to the database.</summary>
public sealed class SourceTestLinkTests
{
    private const string SourceProject = "src/Shop/Shop.csproj";
    private const string TestProject = "tests/Shop.Tests/Shop.Tests.csproj";

    private const string Shapes = """
        namespace Shop;
        public interface IShape { int Area(); }
        public class Square : IShape { public int Area() => 1; }
        public class Circle : IShape { public int Area() => 2; }
        public interface IClock { int Now(); }
        public class SystemClock : IClock { public int Now() => 3; }
        public abstract class Report { public string Print() => Title(); public abstract string Title(); public virtual int Pages() => 1; }
        public class Invoice : Report { public override string Title() => "i"; public override int Pages() => base.Pages(); }
        public class Offer : Report { public override string Title() => "o"; }
        """;

    /// <summary>The issue's first case: what the object was created with leaves one implementation.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("IShape shape = new Square(); shape.Area();", "Square.Area Direct")]
    [InlineData("var shape = (IShape)new Circle(); shape.Area();", "Circle.Area Direct")]
    [InlineData("IShape shape; shape = new Square(); shape.Area();", "Square.Area Direct")]
    [InlineData("IShape? shape = new Square(); shape?.Area();", "Square.Area Direct")]
    [InlineData("Report report = new Offer(); report.Title(); report.Pages();", "Offer.Title Direct, Report.Pages Direct")]
    // Nothing says which clock, but there is only one.
    [InlineData("IClock clock = null!; clock.Now();", "SystemClock.Now Direct")]
    // Nothing says which shape, and there are two.
    [InlineData("IShape shape = null!; shape.Area();", "Circle.Area Possible, Square.Area Possible")]
    [InlineData("IShape shape = System.DateTime.Now.Year > 1 ? new Square() : new Circle(); shape.Area();",
        "Circle.Area Possible, Square.Area Possible")]
    [InlineData("IShape shape = new Square(); shape = new Circle(); shape.Area();",
        "Circle.Area Possible, Square.Area Possible")]
    public Task Call_ThroughAnInterfaceOrABaseClass(string code, string expected)
    {
        return CheckAsync(Shapes, $$"""public class Tests { [Fact] public void Test() { {{code}} } }""", expected);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public Task Call_OnTheResultOfAMethodThatCreatesTheObject_IsLinkedToIt()
    {
        return CheckAsync(Shapes, """
            public class Tests
            {
                private static IShape Create() => new Circle();
                [Fact] public void Test() { Create().Area(); }
            }
            """, "Circle.Area Direct");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public Task Call_OnAFieldThatTheClassSets_IsLinkedToWhatItIsSetTo()
    {
        return CheckAsync(Shapes, """
            public class Tests
            {
                private readonly IShape _shape;
                public Tests() { _shape = new Square(); }
                [Fact] public void Test() { _shape.Area(); }
            }
            """, "Square.Area Direct");
    }

    /// <summary>The helper gets the object from the test, so each test is linked to its own shape.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task Call_InAHelperMethod_KnowsWhatTheTestPassed()
    {
        return CheckAsync(Shapes, """
            public class Tests
            {
                private static void Check(IShape shape) { shape.Area(); }
                private static void CheckNew<T>() where T : IShape, new() { new T().Area(); }
                [Fact] public void OfSquare() { Check(new Square()); }
                [Fact] public void OfCircle() { CheckNew<Circle>(); }
            }
            """, "OfCircle: Circle.Area Helper; OfSquare: Square.Area Helper");
    }

    /// <summary>What T stands for decides, first for the interface and then for a class of tests.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Call_WithTypesFilledInForT()
    {
        const string handlers = """
            namespace Shop;
            public class Order { }
            public class Refund { }
            public interface IHandler<T> { void Handle(T item); }
            public class OrderHandler : IHandler<Order> { public void Handle(Order item) { } }
            public class RefundHandler : IHandler<Refund> { public void Handle(Refund item) { } }
            """;

        await CheckAsync(handlers, """
            public class Tests { [Fact] public void Test() { IHandler<Order> handler = null!; handler.Handle(null!); } }
            """, "OrderHandler.Handle Direct");
        await CheckAsync(Shapes, """
            public abstract class ShapeTests<T> where T : IShape, new()
            {
                [Fact] public void Test() { new T().Area(); }
            }
            public class SquareTests : ShapeTests<Square> { }
            """, "Square.Area Direct");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public Task Call_ToAnExplicitImplementation()
    {
        return CheckAsync("""
            namespace Shop;
            public interface ILock { void Open(); }
            public class Door : ILock { void ILock.Open() { } public void Open() { } }
            """, """
            public class Tests { [Fact] public void Test() { ((ILock)new Door()).Open(); } }
            """, "Door.Shop.ILock.Open Direct");
    }

    /// <summary>A call to the base goes to the base, whatever the object is.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task Call_ToTheBase()
    {
        return CheckAsync(Shapes, """
            public class Draft : Report
            {
                public override string Title() => "d";
                public override int Pages() => base.Pages();
            }
            public class Tests { [Fact] public void Test() { new Draft().Pages(); } }
            """, "Report.Pages Helper");
    }

    /// <summary>Every object has these. Before, each of them linked a test to all classes that write their own.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("object item = null!; item.ToString(); item.Equals(item); item.GetHashCode();", "")]
    [InlineData("System.IDisposable item = null!; item.Dispose();", "")]
    [InlineData("object item = new Money(); item.ToString();", "Money.ToString Direct")]
    [InlineData("Money item = null!; item.ToString();", "Money.ToString Direct")]
    [InlineData("System.IDisposable item = new Money(); item.Dispose();", "Money.Dispose Direct")]
    [InlineData("using (System.IDisposable item = null!) { item.ToString(); }", "")]
    public Task Call_ToAMethodOfDotNet_NeedsTheTypeOfTheObject(string code, string expected)
    {
        return CheckAsync("""
            namespace Shop;
            public class Money : System.IDisposable
            {
                public override string ToString() => "m";
                public override bool Equals(object? other) => true;
                public override int GetHashCode() => 1;
                public void Dispose() { }
            }
            public class Basket : System.IDisposable { public override string ToString() => "b"; public void Dispose() { } }
            """, $$"""public class Tests { [Fact] public void Test() { {{code}} } }""", expected);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Run(Calculator.Add);", "Calculator.Add Direct")]
    [InlineData("System.Func<int> add = Calculator.Add; add();", "Calculator.Add Direct")]
    [InlineData("var name = nameof(Calculator.Add);", "")]
    [InlineData("Calculator made = new(); made.ToString();", "Calculator.Calculator Direct")]
    [InlineData("Calculator Make() => new(); Make();", "Calculator.Calculator Direct")]
    public Task Method_PassedOnOrNewWithoutAName(string code, string expected)
    {
        return CheckAsync("""
            namespace Shop;
            public class Calculator { public Calculator() { } public static int Add() => 1; }
            """, $$"""
            public class Tests
            {
                private static void Run(System.Func<int> run) { run(); }
                [Fact] public void Test() { {{code}} }
            }
            """, expected);
    }

    /// <summary>A mock runs none of the classes that implement its interface, and its setup runs nothing.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task Mock_IsNoTestOfAnImplementation()
    {
        return CheckAsync(Shapes, """
            public class Tests
            {
                [Fact] public void Test()
                {
                    var shape = new Moq.Mock<IShape>();
                    shape.Setup(x => x.Area());
                    shape.Object.Area();
                    IClock clock = shape.Object is null ? null! : new SystemClock();
                    clock.Now();
                }
            }
            """, "SystemClock.Now Direct");
    }

    /// <summary>What the framework runs before the test belongs to it, for each framework in its own way.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("public class Tests { public Tests() { new Square().Area(); } [Fact] public void Test() { } }")]
    [InlineData("public class Tests { private int _area = new Square().Area(); [Fact] public void Test() { } }")]
    [InlineData("public class Tests { [SetUp] public void Start() { new Square().Area(); } [Test] public void Test() { } }")]
    [InlineData("public class Tests { [OneTimeSetUp] public void Start() { new Square().Area(); } [Test] public void Test() { } }")]
    [InlineData("public class Tests { [TestInitialize] public void Start() { new Square().Area(); } [TestMethod] public void Test() { } }")]
    [InlineData("""
        public class Fixture { public Fixture() { new Square().Area(); } }
        public class Tests : IClassFixture<Fixture> { [Fact] public void Test() { } }
        """)]
    [InlineData("""
        public class Fixture { public Fixture() { new Square().Area(); } }
        [CollectionDefinition("shapes")] public class Shared : ICollectionFixture<Fixture> { }
        [Collection("shapes")] public class Tests { [Fact] public void Test() { } }
        """)]
    [InlineData("""
        public class Start { [SetUp] public void Begin() { new Square().Area(); } }
        public class Tests : Start { [Test] public void Test() { } }
        """)]
    public Task Fixture_BelongsToTheTest(string tests)
    {
        // Each member on a line of its own, as in real code.
        return CheckAsync(Shapes, tests.Replace(" [", "\n["), "Square.Area Helper");
    }

    /// <summary>A type can declare how another becomes it. The object is of the type that it becomes.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("IPrice price = Field; price.Tax();")]
    [InlineData("Money money = 12; IPrice price = money; price.Tax();")]
    [InlineData("Money money; money = 12; IPrice price = money; price.Tax();")]
    [InlineData("IPrice price = Create(); price.Tax();")]
    [InlineData("Check(12);")]
    [InlineData("IPrice price = (Money)12; price.Tax();")]
    public async Task Call_OnAConvertedValue_IsLinkedToTheTypeThatItBecomes(string code)
    {
        await CheckAsync("""
            public interface IPrice { int Tax(); }
            public struct Money : IPrice
            {
                public static implicit operator Money(int value) => default;
                public int Tax() => 1;
            }
            public class Rent : IPrice { public int Tax() => 2; }
            """, $$"""
            public class Tests
            {
                private static readonly Money Field = 12;
                private static Money Create() => 12;
                private static void Check(Money money) { IPrice price = money; price.Tax(); }
                [Fact]
                public void Test() { {{code}} }
            }
            """, code.StartsWith("Check") ? "Money.Tax Helper" : "Money.Tax Direct");
    }

    /// <summary>A static field gets its value once for all tests of the class. Only one that reads it uses what created it.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("", "")]
    [InlineData("_ = nameof(Shape);", "")]
    [InlineData("_ = new Tests();", "")]
    [InlineData("_ = Shape;", "Square.Create Helper")]
    [InlineData("Shape.ToString();", "Square.Create Helper")]
    [InlineData("Read();", "Square.Create Helper")]
    [InlineData("_ = Samples.Other;", "Circle.Create Helper")]
    [InlineData("_ = Samples<Square>.Any;", "Square.Area Helper")]
    public Task StaticField_BelongsToTheTestsThatReadIt(string code, string expected)
    {
        return CheckAsync("""
            public class Square
            {
                public static Square Create() => null!;
                public int Area() => 1;
            }
            public class Circle { public static Circle Create() => null!; }
            """, $$"""
            public static class Samples { public static readonly Circle Other = Circle.Create(); }
            public static class Samples<T> where T : Square, new()
            {
                public static int Any { get; } = new T().Area();
            }
            public class Tests
            {
                public static readonly Square Shape = Square.Create();
                private static void Read() { _ = Shape; }
                [Fact]
                public void Test() { {{code}} }
            }
            """, expected);
    }

    /// <summary>The data that an attribute names is made for the test.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task StaticField_NamedByAnAttribute_BelongsToTheTest()
    {
        return CheckAsync("public class Square { public static Square[] All() => []; }", """
            public class SourceAttribute(string name) : System.Attribute { public string Name => name; }
            public class Tests
            {
                private static readonly Square[] Shapes = Square.All();
                [Fact]
                [Source(nameof(Shapes))]
                public void Test() { }
                [Fact]
                public void Other() { }
            }
            """, "Square.All Helper");
    }

    /// <summary>The end of a test isn't what it tests.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task Teardown_IsNotFollowed()
    {
        return CheckAsync(Shapes, """
            public class Tests { [TearDown] public void End() { new Square().Area(); }
                [Test] public void Test() { } }
            """, "");
    }

    /// <summary>One link for each test and method, and that the best one.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public Task SeveralWaysToOneMethod_KeepTheBest()
    {
        return CheckAsync(Shapes, """
            public class Tests
            {
                private static void Any(IShape shape) { shape.Area(); }
                [Fact] public void Test() { IShape shape = null!; Any(shape); new Square().Area(); }
            }
            """, "Circle.Area Possible, Square.Area Direct");
    }

    /// <summary>
    /// An analysis of the same code again finds the same calls. It used to find more: only then did it know the classes
    /// that come after a call.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SecondAnalysis_AddsNothing()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var (db, analyzer) = await CreateAsync(connection, """
            namespace Shop;
            public class Plan { public int Size(IShape shape) => shape.Area(); }
            public interface IShape { int Area(); }
            public class Square : IShape { public int Area() => 1; }
            public class Circle : IShape { public int Area() => 2; }
            """, "public class Tests { [Fact] public void Test() { new Plan().Size(new Square()); } }");

        await AnalyzeAsync(analyzer);
        var first = await CallsAsync(db);
        await AnalyzeAsync(analyzer);

        Assert.Equal(
            ["Size -> Circle.Area Possible", "Size -> IShape.Area Direct", "Size -> Square.Area Possible"],
            first.Where(x => x.StartsWith("Size", StringComparison.Ordinal)));
        Assert.Equal(first, await CallsAsync(db));
    }

    private static async Task CheckAsync(string production, string tests, string expected)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var (db, analyzer) = await CreateAsync(connection, production, tests);
        await AnalyzeAsync(analyzer);

        var links = await (
                from link in db.SourceTestMappings
                join test in db.Members on link.TestMemberId equals test.Id
                join source in db.Members on link.SourceMemberId equals source.Id
                join type in db.Objects on source.ObjectEntityId equals type.Id
                select new { Test = test.Name, Type = type.Name, Source = source.Name, link.LinkKind, link.ResolverVersion })
            .ToListAsync();
        Assert.All(links, x => Assert.Equal(RoslynSourceTestTraceService.ResolverVersion, x.ResolverVersion));
        var byTest = links
            .GroupBy(x => x.Test)
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => (Test: x.Key, Links: string.Join(", ", x
                .Select(y => $"{y.Type}.{(y.Source == ".ctor" ? y.Type : y.Source)} {y.LinkKind}")
                .Order(StringComparer.Ordinal))))
            .ToList();
        Assert.Equal(expected, string.Join("; ", byTest.Select(x => byTest.Count == 1 ? x.Links : $"{x.Test}: {x.Links}")));
    }

    private static async Task<List<string>> CallsAsync(TestMapDbContext db)
    {
        return (await (
                from call in db.Invocations
                join caller in db.Members on call.MemberId equals caller.Id
                join called in db.Members on call.InvokedMemberId equals called.Id
                join type in db.Objects on called.ObjectEntityId equals type.Id
                select new { Caller = caller.Name, Type = type.Name, Called = called.Name, call.LinkKind })
            .ToListAsync())
            .Select(x => $"{x.Caller} -> {x.Type}.{x.Called} {x.LinkKind}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static async Task AnalyzeAsync(AnalyzeProjectService analyzer)
    {
        var memberIds = new Dictionary<string, int>(StringComparer.Ordinal);
        await analyzer.AnalyzeProjectAsync(ProjectAt(SourceProject), memberIds);
        await analyzer.AnalyzeProjectAsync(ProjectAt(TestProject, SourceProject), memberIds);
        await analyzer.RefreshSourceTestMappingsAsync(memberIds.Values, MemberAnalysisOrigin.Baseline());
    }

    private static CSharpProjectModel ProjectAt(string path, params string[] references)
    {
        return new CSharpProjectModel(
            projectReferences: [.. references],
            documentFilePaths: [],
            buildTargets: ["net10.0"],
            buildMetadata: new ProjectBuildMetadataModel { DefaultBuildTarget = "net10.0" },
            filePath: path);
    }

    private static async Task<(TestMapDbContext, AnalyzeProjectService)> CreateAsync(
        SqliteConnection connection, string production, string tests)
    {
        var db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Projects.Add(new ProjectEntity
        {
            Id = 1, Owner = "owner", RepoName = "repo", DirectoryPath = ".", ContentHash = "project"
        });
        await db.SaveChangesAsync();

        var context = new ProjectContext(new ProjectModel(config: new TestMapConfig())
        {
            DbId = 1,
            Solutions = [new CSharpSolutionModel(projects: [SourceProject, TestProject], filePath: "Shop.sln")]
        });
        var workspace = new FixedWorkspace(CreateSolution(production, tests));
        return (db, new AnalyzeProjectService(
            context,
            new ProjectStructureRepository(db, new CSharpSolutionRepository(db), new CSharpProjectRepository(db)),
            new FileRepository(db),
            new ObjectRepository(db),
            new MemberRepository(db),
            new InvocationRepository(db),
            workspace,
            new SourceTestMappingRefreshService(context, db, new RoslynSourceTestTraceService(context, db, workspace)),
            new TestAssertionStrengthRepository(db)));
    }

    private static Solution CreateSolution(string production, string tests)
    {
        // Each stands for a package: the names are what counts.
        const string frameworks = """
            namespace Xunit
            {
                public class FactAttribute : System.Attribute { }
                public class CollectionAttribute : System.Attribute { public CollectionAttribute(string name) { } }
                public class CollectionDefinitionAttribute : System.Attribute { public CollectionDefinitionAttribute(string name) { } }
                public interface IClassFixture<T> { }
                public interface ICollectionFixture<T> { }
            }
            namespace NUnit.Framework.Interfaces { public interface ITestBuilder { } }
            namespace NUnit.Framework
            {
                public class TestAttribute : System.Attribute, Interfaces.ITestBuilder { }
                public class SetUpAttribute : System.Attribute { }
                public class OneTimeSetUpAttribute : System.Attribute { }
                public class TearDownAttribute : System.Attribute { }
            }
            namespace Microsoft.VisualStudio.TestTools.UnitTesting
            {
                public class TestMethodAttribute : System.Attribute { }
                public class TestInitializeAttribute : System.Attribute { }
            }
            namespace Moq
            {
                public class Mock<T> { public T Object => default!; public void Setup<R>(System.Func<T, R> call) { } }
            }
            """;
        MetadataReference core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var package = new MemoryStream();
        Assert.True(CSharpCompilation
            .Create("Frameworks", [CSharpSyntaxTree.ParseText(frameworks)], [core], options)
            .Emit(package).Success);
        MetadataReference library = MetadataReference.CreateFromImage(package.ToArray());

        var (sourceId, testId) = (ProjectId.CreateNewId(), ProjectId.CreateNewId());
        ProjectInfo Info(ProjectId id, string path, params ProjectReference[] references)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            return ProjectInfo.Create(id, VersionStamp.Create(), name, name, LanguageNames.CSharp, path,
                compilationOptions: options, metadataReferences: [core, library], projectReferences: references);
        }

        return new AdhocWorkspace().CurrentSolution
            .AddProject(Info(sourceId, SourceProject))
            .AddDocument(DocumentId.CreateNewId(sourceId), "Shop.cs", SourceText.From(production), filePath: "src/Shop/Shop.cs")
            .AddProject(Info(testId, TestProject, new ProjectReference(sourceId)))
            .AddDocument(DocumentId.CreateNewId(testId), "Tests.cs",
                SourceText.From("using Xunit;\nusing NUnit.Framework;\nusing Microsoft.VisualStudio.TestTools.UnitTesting;\nusing Shop;\nnamespace Shop.Tests;\n" + tests),
                filePath: "tests/Shop.Tests/Tests.cs");
    }

    private sealed class FixedWorkspace(Solution solution) : IStaticAnalysisWorkspace
    {
        public IReadOnlyList<string> WorkspaceFailures => [];

        public void ClearWorkspaceFailures()
        {
        }

        public Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(solution);
        }

        public Task<Project> OpenProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(solution.Projects.Single(x => x.FilePath == projectPath));
        }

        public Task<Project> RefreshProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            return OpenProjectAsync(projectPath, cancellationToken);
        }
    }
}
