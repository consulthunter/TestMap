using Microsoft.Build.Locator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LibGit2Sharp;
using TestMap.App;
using TestMap.Execution;
using TestMap.Execution.Steps;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Runs;
using TestMap.Services;
using TestMap.Services.Configuration;
using TestMap.Services.TestExecution.Images;

namespace TestMap.EndToEndTests;

public sealed partial class CollectTestsEndToEndTests : IDisposable
{
    private readonly List<string> _directoriesToDelete = [];
    private readonly List<IDisposable> _disposables = [];

    /// <summary>
    /// Verifies that the collect-tests workflow analyzes the external example project and writes persisted collection output.
    /// </summary>
    [Fact]
    [Trait("Category", "EndToEnd")]
    [Trait("Execution", "LocalOnly")]
    public async Task CollectTestsPipeline_WithTestMapExample_PersistsAnalysisAndValidationOutput()
    {
        // Arrange
        RegisterMSBuildDefaults();

        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CollectTestsProject");
        Assert.True(
            Directory.Exists(fixturePath),
            $"The TestMap-Example fixture repository was not found at {fixturePath}.");

        var (project, context, provider, outputPath) = await PrepareAsync(path => CopyDirectory(fixturePath, path));

        // The real run can be put together, with the step that builds an image. This test doesn't start that step.
        Assert.NotNull(provider.GetRequiredService<CollectTestsRun>());

        var pipeline = new RunPipeline(
        [
            provider.GetRequiredService<CloneRepoStep>(),
            provider.GetRequiredService<LoadDatabaseStep>(),
            provider.GetRequiredService<ExtractInfoStep>(),
            provider.GetRequiredService<InsertProjectInfoStep>(),
            provider.GetRequiredService<AnalyzeProjectStep>(),
            provider.GetRequiredService<CollectCodeMetricsStep>(),
            provider.GetRequiredService<CollectTestSmellsStep>(),
            new SeedPassingTestRunStep(provider.GetRequiredService<TestMapDbContext>()),
            provider.GetRequiredService<WriteCollectTestsResultStep>()
        ]);
        var executor = new ProjectPipelineExecutor(context, pipeline);

        // Act
        await executor.RunAsync();

        // Assert
        var db = provider.GetRequiredService<TestMapDbContext>();
        Assert.True(File.Exists(project.DatabasePath));
        Assert.NotEmpty(await db.CSharpSolutions.ToListAsync());
        Assert.NotEmpty(await db.CSharpProjects.ToListAsync());
        Assert.NotEmpty(await db.Objects.ToListAsync());
        Assert.NotEmpty(await db.Members.Where(x => x.IsTestMember).ToListAsync());
        Assert.NotEmpty(await db.TestRuns.Where(x => x.Success).ToListAsync());

        var validationCsvPath = Path.Combine(outputPath, "project-validation.csv");
        Assert.True(File.Exists(validationCsvPath));
        var validationCsv = await File.ReadAllTextAsync(validationCsvPath);
        Assert.Contains("https://github.com/testmap-fixtures/TestMap-Example.git", validationCsv);
        var validationRow = ReadSingleCsvRecord(validationCsv);
        Assert.Equal("testmap-fixtures", validationRow["Owner"]);
        Assert.Equal("TestMap-Example", validationRow["Repo"]);
        Assert.Equal("False", validationRow["Restores"]);
        Assert.Equal("False", validationRow["Builds"]);
        Assert.Equal("False", validationRow["TestsRun"]);
        Assert.Equal("True", validationRow["TestsPass"]);
        Assert.Equal("e2e-seeded-baseline", validationRow["BaselineRunId"]);
    }

    /// <summary>
    /// The tests of this repository run as net10.0, the last one that the project lists. It lists others for Windows alone,
    /// with the name of the first list in it. The code has to be read for net10.0 too (#126, #127).
    /// </summary>
    [Fact]
    [Trait("Category", "EndToEnd")]
    [Trait("Execution", "LocalOnly")]
    public async Task CollectTestsPipeline_ProjectsForSeveralFrameworks_ReadsTheCodeThatTheTestsRun()
    {
        RegisterMSBuildDefaults();
        var (project, context, provider, _) = await PrepareAsync(path =>
        {
            void Write(string file, string content)
            {
                var target = Path.Combine(path, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, content);
            }

            Write("nuget.config", "<configuration><packageSources><clear /></packageSources></configuration>");
            Write("All.slnx", """
                <Solution>
                  <Project Path="Shop/Shop.csproj" /><Project Path="Tax/Tax.csproj" /><Project Path="Shop.Tests/Shop.Tests.csproj" />
                </Solution>
                """);
            Write("Shop/Shop.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks></PropertyGroup>
                </Project>
                """);
            Write("Shop/Order.cs", """
                namespace Shop;
                public class Order
                {
                    public static int Price() { return 1; }
                #if NET
                    public static int NewPrice() { return 2; }
                #else
                    public static int OldPrice() { return 3; }
                #endif
                }
                """);
            Write("Tax/Tax.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Shop/Shop.csproj" /></ItemGroup>
                </Project>
                """);
            Write("Tax/Rate.cs", "namespace Tax; public class Rate { public static int Of() { return Shop.Order.Price(); } }");
            Write("Shop.Tests/Shop.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net472;net10.0</TargetFrameworks>
                    <TargetFrameworks Condition=" '$(OS)' == 'Windows_NT' ">net48;$(TargetFrameworks)</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="xunit" Version="2.9.3" />
                    <ProjectReference Include="../Shop/Shop.csproj" />
                    <ProjectReference Include="../Tax/Tax.csproj" />
                  </ItemGroup>
                </Project>
                """);
            Write("Shop.Tests/OrderTests.cs", """
                using Xunit;
                namespace Shop.Tests;
                public class OrderTests
                {
                    [Fact] public void Always() { Assert.Equal(1, Order.Price()); }
                    [Fact] public void OfTax() { Assert.Equal(1, Tax.Rate.Of()); }
                #if NET
                    [Fact] public void OnlyNew() { Assert.Equal(2, Order.NewPrice()); }
                #else
                    [Fact] public void OnlyOld() { Assert.Equal(3, Order.OldPrice()); }
                #endif
                }
                """);
        });

        await new ProjectPipelineExecutor(context, new RunPipeline(
        [
            provider.GetRequiredService<CloneRepoStep>(),
            provider.GetRequiredService<LoadDatabaseStep>(),
            provider.GetRequiredService<ExtractInfoStep>(),
            provider.GetRequiredService<InsertProjectInfoStep>(),
            provider.GetRequiredService<AnalyzeProjectStep>(),
            provider.GetRequiredService<CollectCodeMetricsStep>(),
            provider.GetRequiredService<CollectTestSmellsStep>()
        ])).RunAsync();

        var db = provider.GetRequiredService<TestMapDbContext>();
        var projects = await db.CSharpProjects.ToDictionaryAsync(x => Path.GetFileNameWithoutExtension(x.FilePath));
        Assert.Equal(["net472", "net10.0"], projects["Shop.Tests"].BuildTargets);
        Assert.Equal(
            ("net10.0", "net10.0", "netstandard2.0"),
            (projects["Shop.Tests"].DefaultBuildTarget, projects["Shop"].DefaultBuildTarget, projects["Tax"].DefaultBuildTarget));
        var members = await db.Members.ToListAsync();
        Assert.Equal(["Always", "OfTax", "OnlyNew"], members.Where(x => x.IsTestMember).Select(x => x.Name).Order());
        Assert.Equal(["NewPrice", "Of", "Price"], members.Where(x => !x.IsTestMember).Select(x => x.Name).Order());
        // Every method once, also one that is read a second time because Tax uses it as .NET Standard.
        var measured = await db.CodeMetrics.Where(x => x.MemberId != null).Select(x => x.MemberId!.Value).ToListAsync();
        Assert.Equal(members.Select(x => x.Id).Order(), measured.Order());
        string NameOf(int id) => members.Single(x => x.Id == id).Name;
        var calls = await db.Invocations.Where(x => x.InvokedMemberId != null).ToListAsync();
        Assert.Contains("Of Price", calls.Select(x => $"{NameOf(x.MemberId)} {NameOf(x.InvokedMemberId!.Value)}"));
        var links = await db.SourceTestMappings.ToListAsync();
        Assert.Equal(
            ["Always Price", "OfTax Of", "OnlyNew NewPrice"],
            links.Select(x => $"{NameOf(x.TestMemberId)} {NameOf(x.SourceMemberId)}").Order());
    }

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables))
        {
            disposable.Dispose();
        }

        SqliteConnection.ClearAllPools();

        foreach (var directory in Enumerable.Reverse(_directoriesToDelete))
        {
            if (Directory.Exists(directory))
            {
                ResetFileAttributes(directory);
                Directory.Delete(directory, true);
            }
        }
    }

    /// <summary>A repository at a commit of its own, cloned and set up as a run of <c>collect-tests</c> does it.</summary>
    private async Task<(ProjectModel Project, ProjectContext Context, ServiceProvider Provider, string OutputPath)> PrepareAsync(
        Action<string> writeRepository)
    {
        var rootPath = CreateTemporaryDirectory();
        var targetRepoPath = Path.Combine(rootPath, "Temp", "TestMap-Example");
        writeRepository(targetRepoPath);
        InitializeGitRepository(targetRepoPath);
        return await StartAsync(rootPath, "Output");
    }

    /// <summary>A start of the program for the repository that is in the folder already.</summary>
    /// <param name="output">The name of the output folder. Another study has another one.</param>
    /// <param name="docker">A stand-in for Docker, for the steps that need it.</param>
    private async Task<(ProjectModel Project, ProjectContext Context, ServiceProvider Provider, string OutputPath)> StartAsync(
        string rootPath, string output, IDockerCli? docker = null)
    {
        var logsPath = Path.Combine(rootPath, "Logs");
        var tempPath = Path.Combine(rootPath, "Temp");
        var outputPath = Path.Combine(rootPath, output);
        var dataPath = Path.Combine(rootPath, "Data");
        Directory.CreateDirectory(logsPath);
        Directory.CreateDirectory(outputPath);
        Directory.CreateDirectory(dataPath);

        var targetFilePath = Path.Combine(dataPath, "targets.txt");
        await File.WriteAllTextAsync(
            targetFilePath,
            "https://github.com/testmap-fixtures/TestMap-Example.git");

        var config = CreateConfig(targetFilePath, logsPath, tempPath, outputPath);
        var configurationService = new ConfigurationService(config)
        {
            RunMode = RunMode.CollectTests
        };
        await configurationService.ConfigureRunAsync();

        var project = Assert.Single(configurationService.ProjectModels);
        project.EnsureProjectLogDir();
        Assert.Contains(
            Path.Combine(configurationService.RunDate, $"{configurationService.RunStartedAtUtc:HH-mm-ss}_testmap-fixtures-testmap-example"),
            project.LogsFilePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(project.ProjectId + ".log", Path.GetFileName(project.LogsFilePath));
        project.EnsureProjectOutputDir();
        if (project.Logger is IDisposable loggerDisposable) _disposables.Add(loggerDisposable);
        var context = new ProjectContext(project);

        var provider = BuildServiceProvider(configurationService, config, context, docker);
        _disposables.Add(provider);
        await InitializeDatabaseAsync(provider);
        return (project, context, provider, outputPath);
    }

    private static void RegisterMSBuildDefaults()
    {
        if (!MSBuildLocator.IsRegistered)
        {
            MSBuildLocator.RegisterDefaults();
        }
    }

    private static ServiceProvider BuildServiceProvider(
        IConfigurationService configurationService,
        TestMapConfig config,
        ProjectContext context,
        IDockerCli? docker)
    {
        var services = new ServiceCollection();
        services.AddTestMapServices(configurationService, config, context);
        if (docker != null) services.AddScoped(_ => docker);
        return services.BuildServiceProvider();
    }

    private static async Task InitializeDatabaseAsync(ServiceProvider provider)
    {
        var db = provider.GetRequiredService<TestMapDbContext>();
        var initializer = provider.GetRequiredService<TestMapDatabaseInitializer>();
        await initializer.InitializeAsync(db);
    }

    private static TestMapConfig CreateConfig(
        string targetFilePath,
        string logsPath,
        string tempPath,
        string outputPath)
    {
        return new TestMapConfig
        {
            RuntimeConfig =
            {
                MaxConcurrency = 1,
                FilePaths =
                {
                    TargetFilePath = targetFilePath,
                    LogsDirPath = logsPath,
                    TempDirPath = tempPath,
                    OutputDirPath = outputPath
                },
                Docker =
                {
                    DefaultContext = "desktop-linux",
                    Images =
                    {
                        ValidationSdkAll = "testmap4/validation-sdk-all:latest"
                    }
                },
                Project =
                {
                    KeepProjectFiles = true
                }
            }
        };
    }

    private string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TestMap.EndToEndTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directoriesToDelete.Add(path);
        return path;
    }

    private static void InitializeGitRepository(string path)
    {
        Repository.Init(path);
        using var repository = new Repository(path);
        Commands.Stage(repository, "*");
        var signature = new Signature("TestMap", "testmap@example.invalid", DateTimeOffset.UtcNow);
        repository.Commit("fixture", signature, signature);
    }

    private static void CopyDirectory(string sourceDirectory, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);

        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, directory);
            Directory.CreateDirectory(Path.Combine(targetDirectory, relativePath));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            var targetPath = Path.Combine(targetDirectory, relativePath);
            File.Copy(file, targetPath, overwrite: true);
        }
    }

    private static void ResetFileAttributes(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private static IReadOnlyDictionary<string, string> ReadSingleCsvRecord(string csv)
    {
        var lines = csv
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        Assert.True(lines.Count >= 2, "Expected project-validation.csv to contain a header and at least one row.");

        var headers = SplitCsvLine(lines[0]);
        var values = SplitCsvLine(lines[1]);
        Assert.Equal(headers.Count, values.Count);

        return headers
            .Select((header, index) => new { header, value = values[index] })
            .ToDictionary(x => x.header, x => x.value, StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> SplitCsvLine(string line)
    {
        var values = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var currentChar = line[i];
            if (currentChar == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (currentChar == ',' && !inQuotes)
            {
                values.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(currentChar);
        }

        values.Add(current.ToString());
        return values;
    }

    private sealed class SeedPassingTestRunStep(TestMapDbContext dbContext) : IPipelineStep
    {
        public async Task ExecuteAsync(ProjectContext? context = null)
        {
            if (context == null) return;

            dbContext.TestRuns.Add(new TestRunEntity
            {
                RunId = "e2e-seeded-baseline",
                ReportRole = TestReportRole.RepositoryBaseline,
                RunDate = DateTime.UtcNow.ToString("O"),
                Success = true,
                Coverage = 85,
                MutationScore = null,
                LogPath = string.Empty,
                CreatedAt = DateTime.UtcNow
            });

            await dbContext.SaveChangesAsync();
        }
    }
}
