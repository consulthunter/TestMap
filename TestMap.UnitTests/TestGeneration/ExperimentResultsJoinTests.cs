using TestMap.Models.Experiment;
using TestMap.Services.Experiment.Reporting;
using TestMap.Services.Targets;

namespace TestMap.UnitTests.TestGeneration;

public sealed class ExperimentResultsJoinTests : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"testmap-join-{Guid.NewGuid():N}");

    private string ResultsPath => Path.Combine(_folder, "results.csv");
    private string PartsFolder => ExperimentResultsWriter.ResolvePartsFolder(ResultsPath);

    [Fact]
    public async Task RowsAreInAFileOfTheirRepositoryUntilTheyAreJoined()
    {
        using var writer = new ExperimentResultsWriter();
        var run = Run("owner/one");
        await writer.AppendAsync(run, Row("a1"));

        Assert.False(File.Exists(ResultsPath));
        Assert.Single(Directory.GetFiles(PartsFolder, "results.csv", SearchOption.AllDirectories));

        await writer.JoinAsync(run);

        Assert.Equal(["a1"], AttemptIds());
        Assert.False(Directory.Exists(PartsFolder));
        Assert.True(File.Exists(ExperimentResultsWriter.ResolveManifestPath(run)));
    }

    [Fact]
    public async Task RunsThatEndTogetherLeaveEveryRowWhole()
    {
        await Parallel.ForEachAsync(Enumerable.Range(0, 12), async (number, _) =>
        {
            using var writer = new ExperimentResultsWriter();
            var run = Run($"owner/repo{number}");
            for (var attempt = 0; attempt < 20; attempt++) await writer.AppendAsync(run, Row($"{number}-{attempt}"));
            await writer.JoinAsync(run);
        });

        Assert.Equal(
            Enumerable.Range(0, 12).SelectMany(x => Enumerable.Range(0, 20).Select(y => $"{x}-{y}")).Order(),
            AttemptIds().Order());
        Assert.False(Directory.Exists(PartsFolder));
    }

    [Fact]
    public async Task RowsOfARunThatIsStillGoingAreLeftToThatRun()
    {
        using var going = new ExperimentResultsWriter();
        var goingRun = Run("owner/going");
        await going.AppendAsync(goingRun, Row("going"));

        using var ending = new ExperimentResultsWriter();
        var endingRun = Run("owner/ending");
        await ending.AppendAsync(endingRun, Row("ending"));
        await ending.JoinAsync(endingRun);
        Assert.Equal(["ending"], AttemptIds());

        await going.AppendAsync(goingRun, Row("going-2"));
        await going.JoinAsync(goingRun);
        Assert.Equal(["ending", "going", "going-2"], AttemptIds());
    }

    [Fact]
    public async Task RowsOfAStoppedRunAreJoinedByTheNextOneWithoutItsHalfRow()
    {
        using (var stopped = new ExperimentResultsWriter())
            await stopped.AppendAsync(Run("owner/stopped"), Row("whole"));
        var part = Assert.Single(Directory.GetFiles(PartsFolder, "results.csv", SearchOption.AllDirectories));
        await File.AppendAllTextAsync(part, "1.0,attempt,half,\"a summary with a\nline break");

        using var next = new ExperimentResultsWriter();
        var run = Run("owner/next");
        await next.AppendAsync(run, Row("next"));
        await next.JoinAsync(run);

        Assert.Equal(["whole", "next"], AttemptIds().OrderDescending());
        Assert.False(Directory.Exists(PartsFolder));
    }

    [Fact]
    public async Task ARowThatIsAlreadyInTheResultsIsNotAddedAgain()
    {
        var run = Run("owner/one");
        foreach (var ids in new[] { new[] { "a1" }, ["a1", "a2"] })
        {
            using var writer = new ExperimentResultsWriter();
            foreach (var id in ids) await writer.AppendAsync(run, Row(id));
            await writer.JoinAsync(run);
        }

        Assert.Equal(["a1", "a2"], AttemptIds());
    }

    [Fact]
    public async Task RowsStayInTheirFolderWhenTheResultsCantTakeThem()
    {
        using var writer = new ExperimentResultsWriter();
        var run = Run("owner/one");
        await writer.AppendAsync(run, Row("a1"));
        await File.WriteAllTextAsync(ResultsPath, "other,columns\n1,2\n");

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.JoinAsync(run));
        Assert.Equal("other,columns\n1,2\n", await File.ReadAllTextAsync(ResultsPath));

        File.Delete(ResultsPath);
        using var next = new ExperimentResultsWriter();
        await next.JoinAsync(Run("owner/next"));
        Assert.Equal(["a1"], AttemptIds());
    }

    [Fact]
    public async Task RequireCurrentColumns_AlsoLooksAtRowsThatWaitToBeJoined()
    {
        var part = Directory.CreateDirectory(Path.Combine(PartsFolder, "old"));
        await File.WriteAllTextAsync(Path.Combine(part.FullName, "results.csv"), "other,columns\n");

        var problem = Assert.Throws<InvalidOperationException>(
            () => ExperimentResultsWriter.RequireCurrentColumns(ResultsPath));
        Assert.Contains("old", problem.Message);
    }

    [Fact]
    public async Task SharedFile_KeepsTheOthersWaiting()
    {
        var path = Path.Combine(_folder, "counter");
        await Parallel.ForEachAsync(Enumerable.Range(0, 40), async (_, token) =>
        {
            await using var held = await SharedFile.LockAsync(path, token);
            var count = File.Exists(path) ? int.Parse(await File.ReadAllTextAsync(path, token)) : 0;
            await File.WriteAllTextAsync(path, $"{count + 1}", token);
        });

        Assert.Equal("40", await File.ReadAllTextAsync(path));
    }

    private ExperimentRun Run(string repository)
    {
        return new ExperimentRun
        {
            RunUid = Guid.NewGuid().ToString("N"),
            RepositoryIdentity = repository,
            ResultsFilePath = ResultsPath,
            StartedAt = DateTime.UtcNow
        };
    }

    private static ExperimentResultFileRow Row(string attemptId)
    {
        return new ExperimentResultFileRow
        {
            AttemptId = attemptId,
            ExperimentRunUid = "run",
            TargetId = new string('a', 64), RepositoryIdentity = "owner/repo",
            RequestedCommit = Commit, ResolvedCommit = Commit, CommitHash = Commit,
            TargetManifestSha256 = new string('b', 64), TargetSourceSha256 = new string('c', 64),
            ProvenancePolicyVersion = "pinned-target-v1", WorkspaceIntegrityStatus = "VerifiedClean",
            FailureSummary = "two lines,\nwith a \"quote\""
        };
    }

    private List<string> AttemptIds()
    {
        return CsvRecords.Split(File.ReadAllText(ResultsPath)).Skip(1).Select(x =>
        {
            var fields = CsvRecords.Fields(x);
            Assert.Contains("two lines,\nwith a \"quote\"", fields);
            return fields[2];
        }).ToList();
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }
}
