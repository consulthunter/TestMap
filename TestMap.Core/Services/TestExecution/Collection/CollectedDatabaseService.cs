using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>
/// Collects a repository once for all studies. What a run collects goes into a new database in its output folder, and once that
/// is complete, a copy is saved that nothing writes to any more. Every other study starts from a copy of the saved one.
/// <see cref="CollectionRules.Reuse"/> decides whether it still stands.
/// </summary>
public sealed class CollectedDatabaseService(
    ProjectContext context,
    TestMapDbContext database,
    TestMapDatabaseInitializer initializer,
    CollectedResultsStore results,
    ProjectStructureRepository structure,
    IStaticAnalysisWorkspace workspace,
    BuildTestService buildTestService)
{
    /// <summary>Whether the database holds nothing but one collection, so that others can start from it.</summary>
    private bool _isOnlyACollection;

    private SavedImageList Images => SavedImageList.For(context.Project.Config.RuntimeConfig.FilePaths);
    private CollectedDatabaseFolder Folder => CollectedDatabaseFolder.For(context.Project.Config.RuntimeConfig.FilePaths);
    private string DatabasePath => context.Project.DatabasePath!;

    /// <summary>For <c>collect-tests</c>, which always collects again.</summary>
    public async Task StartNewAsync()
    {
        if (await database.ExperimentRuns.AnyAsync())
            throw Refuse("collect-tests puts what it collects into a new database.", string.Empty);
        if (await HasGeneratedTestsAsync())
            Log("The database in the output folder holds generated tests, so it stays, and what is collected is added to it.");
        else
            await ReplaceAsync(() =>
            {
                CollectedDatabaseFolder.RemoveDatabase(DatabasePath);
                return Task.CompletedTask;
            });
    }

    /// <summary>
    /// For <c>experiment</c>: finds what was collected with the same things, and otherwise makes the database ready for
    /// collecting. Nothing is stored about it here, so a problem with Docker takes no result's place.
    /// </summary>
    public async Task FindOrStartNewAsync()
    {
        var hasExperiment = await database.ExperimentRuns.AnyAsync();
        var hasWork = hasExperiment || await HasGeneratedTestsAsync();
        var now = await buildTestService.DescribeCollectionAsync();
        if (now.Key == null)
        {
            Log("Collecting the repository first. " + (now.Image == ImageRules.SharedImage
                ? "It runs in the shared image."
                : "It has no saved image that is in the list."));
            if (!hasWork && now.Image != ImageRules.SharedImage) await StartNewAsync();
            return;
        }

        var own = await results.FindAsync();
        var (canUse, reason) = CollectionRules.Reuse(own, now.Answers, now.Key, hasWork);
        if (canUse)
        {
            if (own!.Key != now.Key)
                context.Logger.Warning(
                    "The packages that read the code are other ones than when the experiment began. It goes on with what was " +
                    "collected then, and its next attempts are read with {Libraries}.", AnalysisLibraries.Versions);
            _isOnlyACollection = !hasWork;
            await UseAsync(own, now.Key, reason);
            return;
        }

        if (hasExperiment && own is { Problem.Length: 0 }) throw Refuse(reason, ", or undo the change to go on with this one");
        if (hasWork)
        {
            Log($"Collecting the repository first, in the database of the output folder. {reason}");
            return;
        }

        if (await FindSavedAsync(now) is { } saved)
        {
            await UseAsync(saved, now.Key, CollectionRules.Reuse(saved, now.Answers, now.Key).Reason);
            return;
        }

        await StartNewAsync();
    }

    /// <summary>
    /// Saves a copy of what was collected, when all of it is there. A study doesn't stop when that isn't possible: the next one
    /// collects again.
    /// </summary>
    public async Task KeepAsync()
    {
        if (!context.IsAnalyzed)
            await results.SaveAnalysisAsync([
                .. context.AnalysisProblems,
                .. workspace.UnreachablePackages.Select(x => $"The packages of {Path.GetFileName(x)} couldn't be downloaded.")
            ]);
        if (!_isOnlyACollection) return;

        var own = await results.FindAsync();
        var problem = own == null ? "It isn't complete, or its image isn't saved." : own.Problem + own.AnalysisProblem;
        if (problem.Length > 0)
        {
            context.Logger.Warning("The database isn't kept for other experiments. {Problem}", problem);
            return;
        }

        try
        {
            await SaveAsync(own!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            context.Logger.Warning(ex, "The database couldn't be kept for other experiments. This one goes on.");
        }
    }

    private async Task SaveAsync(CollectedResults own)
    {
        var name = own.Answers[ImageRules.ImageId];
        var image = (await Images.ReadAsync()).FirstOrDefault(x => x.Image == name);
        // A second start in the same output folder finds its own database, which was saved the first time.
        if (image == null || context.IsAnalyzed && image.Databases.Any(x => x.CollectedWith == own.Key)) return;

        var saved = await Folder.SaveAsync(
            DatabasePath, $"{context.Project.Owner}/{context.Project.RepoName}", image.Commit, image.ImageId, own.Key);
        if (!await Images.AddDatabaseAsync(name, saved))
        {
            Folder.Remove(saved);
            return;
        }

        Log($"Saved a copy of what was collected, for other experiments: {Folder.DatabaseOf(saved)}");
    }

    /// <summary>The newest saved database that still stands. Its copy is in the output folder then.</summary>
    private async Task<CollectedResults?> FindSavedAsync(CollectionNow now)
    {
        var image = (await Images.ReadAsync()).FirstOrDefault(x => x.Image == now.Image && x.ImageId == now.ImageId);
        var databases = image?.NewestDatabaseFirst().Where(x => x.ImageId == now.ImageId).ToList() ?? [];
        if (databases.Count == 0) Log("Collecting the repository first. No database was collected in its image yet.");
        foreach (var saved in databases)
        {
            var collected = await Folder.ReadAsync(saved);
            var (canUse, reason) = collected == null
                ? (false, "The file is gone or can't be read.")
                : CollectionRules.Reuse(collected, now.Answers, now.Key!);
            if (canUse)
                try
                {
                    await ReplaceAsync(() => Folder.CopyAsync(saved, DatabasePath));
                    await DescribeRepositoryAsync();
                    return collected;
                }
                catch (Exception problem) when (problem is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
                {
                    reason = $"It can't be used: {problem.Message.TrimEnd('.')}.";
                }

            Log($"The database that was saved on {saved.SavedAtUtc} isn't used. {reason}");
        }

        return null;
    }

    private async Task UseAsync(CollectedResults collected, string key, string reason)
    {
        await buildTestService.UseCollectedAsync(collected.RunId);
        // The image can have another id here than where it was collected. An experiment's own database keeps what it says.
        if (!await database.ExperimentRuns.AnyAsync()) await results.SaveAsync(collected.RunId, key);
        if (collected.AnalysisProblem.Length > 0)
        {
            Log($"Using the results that are already collected, and analyzing the code again. {reason} {collected.AnalysisProblem}");
            return;
        }

        // The steps after this one ask for the ids of the projects, which the analysis would give them.
        await structure.SaveAsync(context.Project.Solutions, context.Project.Projects);
        context.IsAnalyzed = true;
        Log($"Using what is already collected. {reason}");
    }

    /// <summary>What generate-tests leaves. An agent's or a model's attempt in an experiment has the experiment's row too.</summary>
    private async Task<bool> HasGeneratedTestsAsync()
    {
        return await database.Attempts.AnyAsync() ||
               await database.TestRuns.AnyAsync(x => x.ReportRole != TestReportRole.RepositoryBaseline) ||
               await database.Members.AnyAsync(x => x.OriginKind != MemberOrigin.Baseline);
    }

    /// <summary>Puts another file in the place of the database, when nothing has it open.</summary>
    private async Task ReplaceAsync(Func<Task> replace)
    {
        database.ChangeTracker.Clear();
        await database.Database.CloseConnectionAsync();
        SqliteConnection.ClearPool((SqliteConnection)database.Database.GetDbConnection());
        await replace();
        await initializer.InitializeAsync(database);
        _isOnlyACollection = true;
    }

    /// <summary>The copy is about this target now. The step after this one saves the rest of what is known about it.</summary>
    private async Task DescribeRepositoryAsync()
    {
        var project = await database.Projects.SingleAsync();
        project.ContentHash = context.Project.ContentHash;
        await database.SaveChangesAsync();
    }

    private InvalidOperationException Refuse(string reason, string otherwise)
    {
        var message =
            $"The database in the output folder already holds an experiment. {reason} Choose another output folder " +
            $"(OutputDirPath) for a new study{otherwise}. Nothing in the database was changed: '{DatabasePath}'.";
        // The pipeline only names the kind of an error, and this one says what to do.
        context.Logger.Error("{Problem}", message);
        return new InvalidOperationException(message);
    }

    private void Log(string message)
    {
        context.Logger.Information("{Message:l}", message);
    }
}
