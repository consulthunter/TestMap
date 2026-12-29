using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.ProjectDiscovery.Ci;

namespace TestMap.UnitTests.ProjectDiscovery.Ci;

public sealed class CiWorkflowReaderTests : IDisposable
{
    private const string Build = ".github/workflows/build.yml";

    private readonly string _repository = Directory.CreateTempSubdirectory("testmap-ci-").FullName;

    public CiWorkflowReaderTests()
    {
        Write("tests/A.Tests/A.Tests.csproj", "<Project />");
        Write("tests/B.Tests/B.Tests.csproj", "<Project />");
        Write("App.slnx", """
            <Solution>
              <Project Path="tests/A.Tests/A.Tests.csproj" />
              <Folder Name="/more/"><Project Path="tests\B.Tests\B.Tests.csproj" /></Folder>
            </Solution>
            """);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_APlainJob_GivesEachValueWithItsLine()
    {
        Write(Build, """
            name: build
            on: [push]
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@v4
                  - uses: actions/setup-dotnet@v4
                    with:
                      dotnet-version: |
                        8.0.x
                        10.0.x
                  - run: |
                      dotnet build App.slnx -c Release
                      dotnet test App.slnx -c Release --no-build -f net8.0 --filter "Category!=Slow"
            """);

        var job = Assert.Single(Read().Jobs);

        Assert.Equal("test", job.Name);
        Assert.Equal("linux", job.System);
        Assert.Equal(new CiPlace(Build, 5), job.SystemPlace);
        Assert.Equal(["8.0.x", "10.0.x"], job.Sdks);
        Assert.Equal(new CiPlace(Build, 12), job.SdkPlace);
        Assert.True(job.RunsOnChanges);
        Assert.False(job.HasOpenCondition);
        var command = Assert.Single(job.Commands);
        Assert.Empty(command.Problem);
        Assert.Equal(new CiPlace(Build, 15), command.Place);
        Assert.Equal(["tests/A.Tests/A.Tests.csproj", "tests/B.Tests/B.Tests.csproj"], command.Projects);
        Assert.Equal("App.slnx", command.Target);
        Assert.Equal(CoverageCollectorType.Unknown, command.Collector);
        Assert.Equal("net8.0", command.Framework);
        Assert.Equal("Release", command.Configuration);
        Assert.Equal("Category!=Slow", command.Filter);
        Assert.Empty(command.LeftOut);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("dotnet test App.slnx --collect:\"XPlat Code Coverage\"", CoverageCollectorType.Coverlet)]
    [InlineData("dotnet test App.slnx --collect 'Code Coverage;Format=cobertura'", CoverageCollectorType.MicrosoftCodeCoverage)]
    [InlineData("dotnet-coverage collect dotnet test App.slnx", CoverageCollectorType.MicrosoftCodeCoverage)]
    [InlineData("dotnet test App.slnx --collect Something", CoverageCollectorType.Unknown)]
    [InlineData("dotnet test App.slnx /p:CollectCoverage=true", CoverageCollectorType.Unknown)]
    public void Read_ACollector_GivesTheToolThatTestMapHas(string command, CoverageCollectorType expected)
    {
        Write(Build, $"""
            on: [push]
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      {command}
            """);

        Assert.Equal((string.Empty, expected), Assert.Single(Assert.Single(Read().Jobs).Commands) is var x ? (x.Problem, x.Collector) : default);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_WithoutWorkflows_SaysSoAndNamesTheOtherSystem()
    {
        Write("appveyor.yml", "test_script: dotnet test");

        var reading = Read();

        Assert.Empty(reading.Jobs);
        Assert.Equal(
            [
                "The repository has no GitHub Actions workflow.",
                "appveyor.yml belongs to another CI system, which TestMap doesn't read."
            ],
            reading.Notes);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AMatrix_FollowsExcludeAndInclude()
    {
        Write(Build, """
            on: pull_request
            jobs:
              test:
                strategy:
                  matrix:
                    os: [ubuntu-latest, windows-latest]
                    framework: [net8.0, net10.0]
                    exclude:
                      - os: windows-latest
                        framework: net8.0
                    include:
                      - os: ubuntu-latest
                        configuration: Release
                      - os: macos-latest
                        framework: net10.0
                        configuration: Debug
                runs-on: ${{ matrix.os }}
                steps:
                  - run: dotnet test App.slnx -f ${{ matrix.framework }} -c ${{ matrix.configuration }}
            """);

        var jobs = Read().Jobs;

        Assert.Equal(
            [
                "linux net8.0 Release", "linux net10.0 Release", "windows net10.0 ", "macos net10.0 Debug"
            ],
            jobs.Select(x => $"{x.System} {x.Commands[0].Framework} {x.Commands[0].Configuration}"));
        Assert.Contains("the configuration, which can't be read", jobs[2].Commands[0].LeftOut);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AMatrixThatAnEarlierJobMakes_LeavesItsValuesUnknown()
    {
        Write(Build, """
            on: push
            jobs:
              test:
                strategy:
                  matrix:
                    project: ${{ fromJSON(needs.find.outputs.projects) }}
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test ${{ matrix.project }}
            """);

        var job = Assert.Single(Read().Jobs);

        Assert.Equal("test", job.Name);
        Assert.Contains("can't read", job.Commands[0].Problem);
    }

    /// <summary>A step for one system counts only there. A condition on an event stays open.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("runner.os == 'Linux'", 1, false)]
    [InlineData("${{ runner.os != 'Linux' }}", 0, false)]
    [InlineData("matrix.os == 'ubuntu-latest' && !cancelled()", 1, false)]
    [InlineData("failure() || (runner.os == 'Windows')", 0, false)]
    [InlineData("github.event_name == 'push'", 1, true)]
    [InlineData("runner.os == 'Linux' && github.event_name == 'push'", 1, true)]
    [InlineData("runner.os == 'Windows' && github.event_name == 'push'", 0, false)]
    public void Read_AStepWithACondition_DecidesItWhenItCan(string condition, int commands, bool open)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                strategy:
                  matrix:
                    os: [ubuntu-latest]
                runs-on: ubuntu-latest
                steps:
                  - if: "{condition}"
                    run: dotnet test App.slnx
            """);

        var jobs = Read().Jobs;

        Assert.Equal(commands, jobs.Count);
        Assert.All(jobs, x => Assert.Equal(open, x.HasOpenCondition));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_ValuesFromEnv_AreFilledInUnlessAStepChangesThem()
    {
        Write(Build, """
            on: push
            env:
              CONFIG: Release
              TARGET: App.slnx
            jobs:
              test:
                runs-on: ubuntu-latest
                env:
                  FRAMEWORK: net8.0
                steps:
                  - run: dotnet test $TARGET -c ${CONFIG} -f ${{ env.FRAMEWORK }}
                  - run: echo "CONFIG=Debug" >> $GITHUB_ENV
                  - run: dotnet test $TARGET -c $CONFIG
            """);

        var commands = Assert.Single(Read().Jobs).Commands;

        Assert.Equal("Release", commands[0].Configuration);
        Assert.Equal("net8.0", commands[0].Framework);
        Assert.Empty(commands[1].Configuration);
        Assert.Contains("the configuration, which can't be read", commands[1].LeftOut);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_ThePowerShellOfWindows_ReadsItsOwnVariables()
    {
        Write(Build, """
            on: push
            jobs:
              test:
                runs-on: windows-latest
                env: { CONFIG: Release }
                steps:
                  - run: |
                      dotnet test App.slnx `
                        -c $env:CONFIG
            """);

        var command = Assert.Single(Assert.Single(Read().Jobs).Commands);

        Assert.Equal("Release", command.Configuration);
        Assert.Equal(8, command.Place.Line);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AWorkingDirectory_IsWhereTheTargetIsLookedFor()
    {
        Write(Build, """
            on: push
            defaults:
              run:
                working-directory: tests
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test A.Tests
                  - run: dotnet test
                    working-directory: ./tests/B.Tests
                  - run: |
                      cd B.Tests
                      dotnet test
                  - run: dotnet test
            """);

        var commands = Assert.Single(Read().Jobs).Commands;

        Assert.Equal(["tests/A.Tests/A.Tests.csproj"], commands[0].Projects);
        Assert.Equal(["tests/B.Tests/B.Tests.csproj"], commands[1].Projects);
        Assert.Equal(["tests/B.Tests/B.Tests.csproj"], commands[2].Projects);
        Assert.Equal("`tests` has no solution or project", commands[3].Problem);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AReusableWorkflowAndAnAction_GetTheirInputs()
    {
        Write(Build, """
            on: push
            jobs:
              call:
                uses: ./.github/workflows/test.yml
                with:
                  configuration: Release
            """);
        Write(".github/workflows/test.yml", """
            on:
              workflow_call:
                inputs:
                  configuration: { type: string, default: Debug }
                  sdk: { type: string, default: 9.0.x }
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - uses: ./.github/actions/test
                    with:
                      configuration: ${{ inputs.configuration }}
                      sdk: ${{ inputs.sdk }}
            """);
        Write(".github/actions/test/action.yml", """
            inputs:
              configuration: { required: true }
              sdk: { required: true }
              framework: { default: net9.0 }
            runs:
              using: composite
              steps:
                - uses: actions/setup-dotnet@v4
                  with: { dotnet-version: "${{ inputs.sdk }}" }
                - shell: bash
                  run: dotnet test App.slnx -c ${{ inputs.configuration }} -f ${{ inputs.framework }}
            """);

        var job = Assert.Single(Read().Jobs);

        Assert.Equal(Build, job.CalledFrom);
        Assert.Equal(".github/workflows/test.yml", job.SystemPlace.File);
        Assert.Equal(["9.0.x"], job.Sdks);
        var command = Assert.Single(job.Commands);
        Assert.Equal(new CiPlace(".github/actions/test/action.yml", 11), command.Place);
        Assert.Equal("Release", command.Configuration);
        Assert.Equal("net9.0", command.Framework);
    }

    /// <summary>A workflow that calls itself ends at the limit instead of running forever.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AWorkflowThatCallsItself_Ends()
    {
        Write(Build, """
            on: push
            jobs:
              again:
                uses: ./.github/workflows/build.yml
            """);

        Assert.Contains(Read().Notes, x => x.Contains("which can't be read"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_WhatIsLeftOut_IsNamedWithItsPlace()
    {
        Write(Build, """
            on: push
            jobs:
              shared:
                uses: someone/shared/.github/workflows/test.yml@main
              script:
                runs-on: ubuntu-latest
                steps:
                  - run: ./build.sh --target Test
            """);

        var reading = Read();

        Assert.Empty(reading.Jobs);
        Assert.Equal(
            [
                "No workflow runs `dotnet test` itself.",
                $"{Build}, line 4, uses `someone/shared/.github/workflows/test.yml@main`, a workflow of another repository, which TestMap doesn't read.",
                $"{Build}, line 8, runs the script `./build.sh`, which TestMap doesn't read."
            ],
            reading.Notes);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("for p in tests/*; do dotnet test $p; done", "loop or a condition")]
    [InlineData("if [ -f App.slnx ]; then dotnet test App.slnx; fi", "loop or a condition")]
    [InlineData("false || dotnet test App.slnx", "loop or a condition")]
    [InlineData("find . -name '*.csproj' -exec sh -c 'dotnet test {}' ';'", "inside another command")]
    [InlineData("dotnet test $(ls *.slnx)", "can't read")]
    [InlineData("dotnet test ${{ secrets.TARGET }}", "can't read")]
    [InlineData("dotnet test ../other/Other.slnx", "leaves the repository")]
    [InlineData("dotnet test /etc/Other.slnx", "leaves the repository")]
    [InlineData("cd $SOMEWHERE && dotnet test", "folder that it starts in")]
    [InlineData("dotnet test Missing.slnx", "isn't in the repository")]
    [InlineData("dotnet test App.slnx tests/A.Tests", "more than one target")]
    [InlineData("dotnet test App.slnx --filter Category=Fast", "picks tests")]
    [InlineData("dotnet test App.slnx --filter $FILTER", "value of its filter")]
    [InlineData("dotnet test App.slnx --filter-class Some.Tests", "filter `--filter-class`")]
    [InlineData("dotnet test App.slnx --brand-new", "doesn't know its option")]
    [InlineData("dotnet test App.slnx --list-tests", "only lists")]
    [InlineData("dotnet test App.slnx -- NUnit.Where=\"cat == Fast\"", "after `--`")]
    public void Read_ACommandThatIsNotCertain_GivesTheReason(string run, string problem)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      {run}
            """);

        var command = Assert.Single(Assert.Single(Read().Jobs).Commands);

        Assert.Contains(problem, command.Problem);
        Assert.Empty(command.Projects);
    }

    /// <summary>Every value that is passed on is checked. A shell never sees the text of a workflow.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("-c 'Release; rm -rf /'")]
    [InlineData("-c '--privileged'")]
    [InlineData("-f 'net8.0\" --mount x'")]
    public void Read_AValueWithOtherCharacters_IsLeftOut(string argument)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      dotnet test App.slnx {argument}
            """);

        var command = Assert.Single(Assert.Single(Read().Jobs).Commands);

        Assert.Empty(command.Problem);
        Assert.Empty(command.Configuration);
        Assert.Empty(command.Framework);
        Assert.Single(command.LeftOut);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Category!=Slow&FullyQualifiedName!~Live", true)]
    [InlineData("Category!=Slow|Category=Fast", false)]
    [InlineData("(Category!=Slow)", false)]
    [InlineData("Category!=Slow\\\" --mount", false)]
    [InlineData("Category!=$(id)", false)]
    public void Read_AFilter_IsUsedOnlyWhenItLeavesTestsOut(string filter, bool used)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      dotnet test App.slnx --filter "{filter}"
            """);

        var command = Assert.Single(Assert.Single(Read().Jobs).Commands);

        Assert.Equal(used, command.Problem.Length == 0);
        Assert.Equal(used ? filter : string.Empty, command.Filter);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("dotnet-coverage collect dotnet test App.slnx -c Release")]
    [InlineData("dotnet-coverage collect -f cobertura \"dotnet test App.slnx -c Release\"")]
    [InlineData("DOTNET_NOLOGO=1 dotnet test App.slnx /p:Configuration=Release /p:CollectCoverage=true 2>&1 | tee log.txt")]
    [InlineData("dotnet build && dotnet test App.slnx --configuration=Release --logger trx --collect:'XPlat Code Coverage'")]
    public void Read_ACommandInAnotherForm_IsStillRead(string run)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      {run}
            """);

        var command = Assert.Single(Assert.Single(Read().Jobs).Commands);

        Assert.Empty(command.Problem);
        Assert.Equal(2, command.Projects.Count);
        Assert.Equal("Release", command.Configuration);
        Assert.Empty(command.LeftOut);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("dotnet-version: ${{ secrets.SDK }}", "can't read")]
    [InlineData("global-json-file: ../global.json", "can't read")]
    public void Read_AnSdkThatIsNotCertain_GivesTheReason(string with, string problem)
    {
        Write(Build, $"""
            on: push
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/setup-dotnet@v4
                    with:
                      {with}
                  - run: dotnet test App.slnx
            """);

        var job = Assert.Single(Read().Jobs);

        Assert.Empty(job.Sdks);
        Assert.Contains(problem, job.SdkProblem);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AnSdkAfterTheTestsOrUnderACondition_DoesNotCount()
    {
        Write(Build, """
            on: push
            jobs:
              after:
                runs-on: ubuntu-latest
                steps:
                  - run: dotnet test App.slnx
                  - uses: actions/setup-dotnet@v4
                    with: { dotnet-version: 8.0.x }
              condition:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/setup-dotnet@v4
                    if: github.ref == 'refs/heads/main'
                    with: { dotnet-version: 8.0.x }
                  - run: dotnet test App.slnx
            """);

        var jobs = Read().Jobs;

        Assert.Empty(jobs[0].Sdks);
        Assert.Empty(jobs[0].SdkProblem);
        Assert.Empty(jobs[1].Sdks);
        Assert.Contains("under a condition", jobs[1].SdkProblem);
    }

    /// <summary>
    /// An alias can make a small file huge, or hold itself, which overflows the stack of the YAML loader and ends
    /// the program. Neither may reach it.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AFileThatWouldBreakTheLoader_IsRefused()
    {
        Write(".github/workflows/alias.yml", "? &a [*a]\n: 1\n");
        Write(".github/workflows/deep.yml", "on: " + new string('[', 20_000));
        Write(".github/workflows/broken.yml", "on: push\n\tjobs: }");
        Write(".github/workflows/twice.yml", "on: push\non: pull_request\n");
        Write(".github/workflows/empty.yml", "");

        var reading = Read();

        Assert.Empty(reading.Jobs);
        foreach (var name in new[] { "alias", "deep", "broken", "twice", "empty" })
            Assert.Contains($".github/workflows/{name}.yml can't be read.", reading.Notes);
    }

    /// <summary>A script that breaks off anywhere is still read to its end, in every shell.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Commands_OfAnUnfinishedScript_NeverFail()
    {
        const string script = "a=${B} \"$C ${D}\" 'e' `f` $(g (h)) %I% \\\n ^\n 2>&1 > j | k || l && { m; } <<EOF\n@\"\nn\n\"@ # o\n$env:P";
        foreach (var shell in Enum.GetValues<CiShell>())
            for (var start = 0; start < script.Length; start++)
                for (var end = start; end <= script.Length; end++)
                    Assert.All(
                        new CiScript(script[start..end], shell, new Dictionary<string, string>()).Commands(),
                        x => Assert.NotEmpty(x.Words));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_ASolutionInTheOldFormat_ListsItsProjects()
    {
        Write("App.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "tests", "tests", "{1}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "A.Tests", "tests\A.Tests\A.Tests.csproj", "{2}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Out", "..\Out\Out.csproj", "{3}"
            EndProject
            """);

        Assert.Equal(["tests/A.Tests/A.Tests.csproj"], CiPaths.ProjectsOf(_repository, "", "App.sln").Projects);
        Assert.Equal(
            "the top of the repository has more than one solution or project",
            CiPaths.ProjectsOf(_repository, "", "").Problem);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("tests", "../App.slnx", "App.slnx")]
    [InlineData("tests", ".\\A.Tests\\", "tests/A.Tests")]
    [InlineData("tests", "/github/workspace/App.slnx", "App.slnx")]
    [InlineData("tests", "../../App.slnx", null)]
    [InlineData("", "/github/workspace/../x", null)]
    [InlineData("", "/etc/passwd", null)]
    [InlineData("", "C:\\Windows", null)]
    [InlineData("", "\\\\server\\share", null)]
    [InlineData("", "~/x", null)]
    [InlineData("", "tests/*", null)]
    public void Resolve_APath_StaysInTheRepository(string folder, string path, string? expected)
    {
        Assert.Equal(expected, CiPaths.Resolve(folder, path));
        Assert.Null(CiPaths.Resolve(folder, path + new string('x', 40_000)));
    }

    public void Dispose()
    {
        Directory.Delete(_repository, true);
    }

    private CiReading Read()
    {
        return CiWorkflowReader.Read(_repository);
    }

    private void Write(string path, string content)
    {
        var full = Path.Combine(_repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
