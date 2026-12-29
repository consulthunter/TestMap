using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using Serilog.Events;
using TestMap.App;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Images;

/// <summary>What an image is built from and checked with.</summary>
public sealed class RepositoryImageRequest
{
    public required string DockerContext { get; init; }

    /// <summary>The name it gets once it has passed its check.</summary>
    public required string Name { get; init; }

    public required string Commit { get; init; }
    public required string ToolsImage { get; init; }

    /// <summary>From the top of the repository, with forward slashes.</summary>
    public required IReadOnlyList<string> Solutions { get; init; }

    public required RepositoryEnvironment Environment { get; init; }
    public required string RunId { get; init; }

    /// <summary>The labels of every container, and the start of its name.</summary>
    public required DockerContainerIdentity Container { get; init; }

    /// <summary>Gets everything that Docker and the containers print.</summary>
    public required string LogPath { get; init; }
}

/// <summary>The image that a repository's tests run in, after <see cref="RepositoryImageService.PrepareAsync"/>.</summary>
/// <param name="Id">
/// Docker's id. Later runs use this and never the name, which another run of TestMap can give to a new image meanwhile.
/// </param>
/// <param name="IsSaved">
/// One that isn't, because the limit is reached, is there until <see cref="RepositoryImageService.RemoveAsync"/>.
/// </param>
public sealed record PreparedImage(string Id, bool IsSaved);

/// <summary>
/// Finds a repository's saved image, or builds one, checks it by running the tests three times without a network, and
/// saves it only if every run finds the same tests. See <see cref="ImageRules"/> for the decisions.
/// </summary>
public sealed partial class RepositoryImageService(ProjectContext context, IDockerCli docker)
{
    private const long BytesPerGb = 1_000_000_000;

    /// <summary>The network that every Docker has, with access to the outside.</summary>
    private const string Bridge = "bridge";

    /// <summary>The image that this run made and that isn't saved. No other one is ever removed.</summary>
    private string? _unsavedId;

    private string HowToGoOn =>
        "Results from the two don't belong together. Set RebuildChanged to build a new one, or remove the old one with " +
        $"`images prune --repository {context.Project.Owner}/{context.Project.RepoName}`.";

    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Finds the image of the repository, or builds and checks one. Throws a <see cref="RepositoryImageException"/>
    /// when there is none to use. Otherwise the coverage and the test results of the first run are in the checkout, where
    /// the collectors look for them.
    /// </summary>
    public async Task<PreparedImage> PrepareAsync(RepositoryImageRequest request)
    {
        var reportDirectory = Path.Combine(
            context.Project.OutputPath ?? Path.GetDirectoryName(request.LogPath)!, "image", request.RunId);
        Directory.CreateDirectory(reportDirectory);
        var report = new ImageReport { Image = request.Name, Commit = request.Commit };
        try
        {
            await docker.EnsureDockerContextReadyAsync(request.DockerContext);
            await RemoveLeftoverContainersAsync(request);
            var images = new RepositoryImagesInDocker(docker, request.DockerContext);
            var list = SavedImageList.For(context.Project.Config.RuntimeConfig.FilePaths);

            // Read first, so that a broken list stops this before anything is built.
            var saved = await list.ReadAsync();
            var found = await FindAsync(request, images, saved);
            if (found?.Entry is { } entry)
            {
                await UseSavedAsync(request, entry, report, reportDirectory);
                report.Saved = true;
                return new PreparedImage(entry.ImageId, true);
            }

            if (found == null)
            {
                await BuildAsync(request, report, reportDirectory);
                report.Saved = await CheckNewAsync(request, images, list, report, reportDirectory);
                return new PreparedImage(report.ImageId!, report.Saved);
            }

            // It takes its space already, so the limit has no say here.
            DescribeUnlisted(request, found, report);
            var tests = await CheckAsync(request, found.Id, report, reportDirectory);
            report.SizeBytes = await images.ReadOwnSizeAsync(request.Name);
            await AddToListAsync(request, tests, list, report);
            report.Saved = true;
            return new PreparedImage(found.Id, true);
        }
        catch (RepositoryImageException failure)
        {
            report.Kept = false;
            report.Phase = failure.Phase;
            report.Reason = failure.Message;
            throw;
        }
        catch (Exception failure)
        {
            report.Kept = false;
            report.Reason = $"TestMap or Docker failed, not the repository: {failure.GetType().Name}.";
            throw;
        }
        finally
        {
            await File.WriteAllTextAsync(
                Path.Combine(reportDirectory, "image-check.json"), JsonSerializer.Serialize(report, ReportJson));
        }
    }

    /// <summary>
    /// The saved image that <see cref="PrepareAsync"/> would use, without running anything in it. Null when it would build
    /// or check one. It throws in the same cases.
    /// </summary>
    public async Task<PreparedImage?> FindSavedAsync(RepositoryImageRequest request)
    {
        await docker.EnsureDockerContextReadyAsync(request.DockerContext);
        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        var saved = await SavedImageList.For(context.Project.Config.RuntimeConfig.FilePaths).ReadAsync();
        var found = await FindAsync(request, images, saved);
        return found?.Entry == null ? null : new PreparedImage(found.Id, true);
    }

    /// <summary>The versions of the tools in the shared image, for a repository that runs in it.</summary>
    public async Task<string> ReadSharedToolsAsync(string dockerContext, string toolsImage)
    {
        return await new RepositoryImagesInDocker(docker, dockerContext).ReadToolsAsync(toolsImage);
    }

    /// <summary>
    /// Takes away the image that <see cref="PrepareAsync"/> made and didn't save, once nothing needs it any more. An image
    /// that was there before is never touched.
    /// </summary>
    public async Task RemoveAsync(RepositoryImageRequest request)
    {
        if (_unsavedId is not { } id) return;
        _unsavedId = null;
        var name = RepositoryImageName.Unchecked(request.Name);
        if (await new RepositoryImagesInDocker(docker, request.DockerContext).RemoveAsync(name, id) is { } problem)
            context.Project.Logger?.Warning("The image {Image} is left behind: {Problem}", name, problem);
    }

    /// <summary>
    /// The image under this name, with its entry when the list has it. Null when a new one has to be built. An image
    /// of the same commit that was made in another way ends the repository's run, unless the config allows a new one.
    /// </summary>
    private async Task<FoundImage?> FindAsync(
        RepositoryImageRequest request, RepositoryImagesInDocker images, IReadOnlyList<SavedImage> saved)
    {
        var shared = await images.ReadToolsAsync(request.ToolsImage);
        if (shared.Length == 0 && await images.FindIdAsync(request.ToolsImage) != null)
            throw new RepositoryImageException(
                ImagePhase.Tools,
                "The shared image doesn't say which tools are in it, so a saved image can't be compared with it. Run setup " +
                "to build it again.");

        var mayRebuild = context.Project.Config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged;
        if (await images.FindIdAsync(request.Name) is { } id)
        {
            var entry = saved.FirstOrDefault(x => x.Image == request.Name && x.ImageId == id);
            var tools = await images.ReadToolsAsync(request.Name);
            if (tools.Length == 0) tools = entry?.Tools ?? string.Empty;
            // Unknown tools are never taken for the same ones. Without any shared image there is nothing to compare
            // with, and nothing is needed from it either.
            if (tools.Length > 0 && (shared.Length == 0 || shared == tools)) return new FoundImage(id, tools, entry);
            if (mayRebuild) return null;
            throw new RepositoryImageException(
                ImagePhase.Changed,
                tools.Length == 0
                    ? $"Nothing says which tools the saved image has, and the shared image has {shared}. {HowToGoOn}"
                    : $"The saved image has other tools ({tools}) than the shared image has now ({shared}). {HowToGoOn}");
        }

        var sameCommit = RepositoryImageName.WithoutFingerprint(request.Name);
        var other = (await images.ListAsync()).FirstOrDefault(x =>
            x.Name?.StartsWith(sameCommit, StringComparison.Ordinal) == true && RepositoryImageName.IsKept(x.Name));
        if (other == null || mayRebuild) return null;
        throw new RepositoryImageException(
            ImagePhase.Changed,
            $"An image of this commit was saved with another recipe: {other.Name}, and now it would be {request.Name}. " +
            HowToGoOn);
    }

    /// <summary>The image has passed its check already, so one run is enough: the one for the baseline.</summary>
    private async Task UseSavedAsync(
        RepositoryImageRequest request, SavedImage entry, ImageReport report, string reportDirectory)
    {
        context.Project.Logger?.Information(
            "Using the saved image {Image}, from {SavedAt}.", request.Name, entry.SavedAtUtc);
        report.Reused = true;
        report.ImageId = entry.ImageId;
        report.ToolsImageId = entry.ToolsImageId;
        report.Tools = entry.Tools;
        report.Sdks = entry.Sdks;
        report.RuntimesOf = entry.RuntimesOf;

        var tests = await RunTestsAsync(request, entry.ImageId, 1, 1, report, reportDirectory);
        if (HashMethods(tests) != entry.TestMethodsSha256)
            throw new RepositoryImageException(
                ImagePhase.Check,
                $"The saved image gives other tests than when it was saved: {CountMethods(tests)} test methods, and " +
                $"{entry.TestMethods} then.");
        report.Kept = true;
        report.Reason = $"The image was saved on {entry.SavedAtUtc}, and one run found the same {entry.TestMethods} test methods.";
    }

    /// <summary>An image that the list doesn't have, for example because the list was deleted. It is checked again.</summary>
    private void DescribeUnlisted(RepositoryImageRequest request, FoundImage found, ImageReport report)
    {
        context.Project.Logger?.Information(
            "The image {Image} is there, but not in the list of saved images. Checking it again.", request.Name);
        report.Reused = true;
        report.ImageId = found.Id;
        report.Tools = found.Tools;
        report.Sdks = request.Environment.ImageDotNet!.Sdks;
        report.RuntimesOf = request.Environment.ImageDotNet.RuntimesOf;
    }

    /// <summary>
    /// Checks an image that was just built, and saves it if there is room. Only then does it get its real name, so a
    /// name never leads to an image that is about to go, and one that had the name before keeps it.
    /// </summary>
    private async Task<bool> CheckNewAsync(
        RepositoryImageRequest request,
        RepositoryImagesInDocker images,
        SavedImageList list,
        ImageReport report,
        string reportDirectory)
    {
        var name = RepositoryImageName.Unchecked(request.Name);
        var isInUse = false;
        try
        {
            var tests = await CheckAsync(request, report.ImageId!, report, reportDirectory);
            if (!await HasRoomAsync(request, images, list, report))
            {
                _unsavedId = report.ImageId;
                isInUse = true;
                return false;
            }

            await images.RunAsync(["tag", report.ImageId!, request.Name]);
            await AddToListAsync(request, tests, list, report);
            return true;
        }
        finally
        {
            // Takes away the name. A saved image still has its other one.
            if (!isInUse && report.ImageId is { } id) await images.RemoveAsync(name, id);
        }
    }

    /// <summary>
    /// Counts what Docker has, not one list: every folder with targets has a list of its own, and all of them share this
    /// Docker. A list only spares asking for the size of an image it knows.
    /// </summary>
    private async Task<bool> HasRoomAsync(
        RepositoryImageRequest request, RepositoryImagesInDocker images, SavedImageList list, ImageReport report)
    {
        var size = await images.ReadOwnSizeAsync(RepositoryImageName.Unchecked(request.Name));
        report.SizeBytes = size;
        var limit = context.Project.Config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb;
        if (limit <= 0) return true;

        var sizes = (await list.ReadAsync()).DistinctBy(x => x.ImageId).ToDictionary(x => x.ImageId, x => x.SizeBytes);
        var total = size;
        foreach (var image in (await images.ListAsync()).DistinctBy(x => x.Id))
        {
            if (image.Name is not { } name || name == request.Name ||
                !(RepositoryImageName.IsKept(name) || RepositoryImageName.IsEarlier(name))) continue;
            total += sizes.TryGetValue(image.Id, out var known) ? known : await images.ReadOwnSizeAsync(name);
        }

        if (total <= limit * BytesPerGb) return true;
        context.Project.Logger?.Warning(
            "The image {Image} is used now but not saved: with its {Size:0.0} GB, the saved images would take " +
            "{Total:0.0} GB, and the limit is {Limit} GB.",
            request.Name, (double)size / BytesPerGb, (double)total / BytesPerGb, limit);
        return false;
    }

    private async Task AddToListAsync(
        RepositoryImageRequest request, IReadOnlyCollection<FoundTest> tests, SavedImageList list, ImageReport report)
    {
        await list.AddAsync(new SavedImage
        {
            Repository = $"{context.Project.Owner}/{context.Project.RepoName}".ToLowerInvariant(),
            Commit = request.Commit,
            Image = request.Name,
            ImageId = report.ImageId ?? string.Empty,
            ToolsImageId = report.ToolsImageId ?? string.Empty,
            Tools = report.Tools,
            Sdks = [.. report.Sdks],
            RuntimesOf = [.. report.RuntimesOf],
            SavedAtUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            SizeBytes = report.SizeBytes ?? 0,
            Tests = tests.DistinctBy(x => x.Name).Count(),
            TestMethods = CountMethods(tests),
            TestMethodsSha256 = HashMethods(tests),
            Flaky = report.FlakyTests!.Select(x => x.Test).ToList(),
            CheckRuns = report.Runs.Count,
            Rules = RuleVersions.All
        });
    }

    private static int CountMethods(IEnumerable<FoundTest> tests)
    {
        return tests.DistinctBy(x => x.Method).Count();
    }

    private static string HashMethods(IEnumerable<FoundTest> tests)
    {
        var methods = string.Join('\n', tests.Select(x => x.Method).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(methods)));
    }

    /// <summary>Runs Stryker in the image of <see cref="PrepareAsync"/>. Its reports are in the checkout afterwards.</summary>
    public async Task<int> RunMutationAsync(RepositoryImageRequest request, PreparedImage image, int concurrency)
    {
        List<string> arguments = ["dotnet-stryker", "--run-id", request.RunId, "--solutions", SolutionNames(request)];
        if (concurrency > 0) arguments.AddRange(["--stryker-concurrency", concurrency.ToString()]);
        return await RunAsync(request, image.Id, "mutation", arguments, "mutation", UnpackIntoCheckout);
    }

    /// <summary>
    /// Runs one command of the runner for an attempt, or for the baseline of one method: in a new container of the image,
    /// with only the changed files put in. The results are in the checkout afterwards.
    /// </summary>
    /// <param name="testProject">The path in the container. Its packages are restored when a project file changed.</param>
    /// <param name="resultFolder">The folder to copy out, or null when only the exit code and the log count.</param>
    internal async Task<int> RunWithChangesAsync(
        RepositoryImageRequest request,
        PreparedImage image,
        WorkspaceChanges changes,
        string testProject,
        string part,
        IReadOnlyList<string> runnerArguments,
        string? resultFolder)
    {
        await docker.EnsureDockerContextReadyAsync(request.DockerContext);
        await RemoveLeftoverContainersAsync(request);
        return changes.IsEmpty
            ? await RunAsync(request, image.Id, part, runnerArguments, resultFolder, UnpackIntoCheckout)
            : await RunChangedAsync(request, image.Id, changes, testProject, part, runnerArguments, resultFolder);
    }

    /// <summary>
    /// The container first only waits. Then the files go in, and after that the command runs in it. A project file can
    /// name new packages, which aren't in the image: only then the container has a network, and only until they are
    /// there. The tests never have one.
    /// </summary>
    private async Task<int> RunChangedAsync(
        RepositoryImageRequest request,
        string image,
        WorkspaceChanges changes,
        string testProject,
        string part,
        IReadOnlyList<string> runnerArguments,
        string? resultFolder)
    {
        var name = $"{request.Container.Name}-{part}";
        var labels = request.Container.Labels.SelectMany(label => new[] { "--label", label });
        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        var needsPackages = ImageRules.NeedsPackages(changes.Paths.ToList());
        try
        {
            await images.RunAsync(
            [
                "create", "--pull", "never", "--name", name, .. labels, "--network", needsPackages ? Bridge : "none", image,
                "sleep", "infinity"
            ]);
            await CopyInAsync(images, request, name, changes);
            await images.RunAsync(["start", name]);
            foreach (var paths in changes.Deleted.Chunk(100))
                await images.RunAsync(["exec", name, "rm", "-f", "--", .. paths]);
            if (needsPackages)
            {
                context.Project.Logger?.Information(
                    "The attempt changed a project file, so its packages are restored with a network before the run.");
                // A failure isn't the end here. The build then fails for the same reason, and says so.
                await LogAsync(request, $"Restore in container {name}", await docker.RunDockerAsync(
                    ["--context", request.DockerContext, "exec", name, "dotnet", "restore", testProject]));
                await images.RunAsync(["network", "disconnect", Bridge, name]);
            }

            var result = await docker.RunDockerAsync(
            [
                "--context", request.DockerContext, "exec", name, "python3", "-m", "testmap_runner", .. runnerArguments
            ]);
            await LogAsync(request, $"Container {name}, exit code {result.ExitCode}", result);
            if (result.ExitCode != 0) await RequireRunningAsync(images, name);
            if (resultFolder != null) await CopyOutAsync(request, name, resultFolder, UnpackIntoCheckout);
            return result.ExitCode;
        }
        finally
        {
            await docker.RunDockerAsync(["--context", request.DockerContext, "rm", "-f", name]);
        }
    }

    private async Task CopyInAsync(
        RepositoryImagesInDocker images, RepositoryImageRequest request, string container, WorkspaceChanges changes)
    {
        if (changes.Files.Count == 0) return;

        // By Docker's clock, which also timed the build in the image. The clock of this machine can differ from it.
        var created = await images.RunAsync(["inspect", "--format", "{{.Created}}", container]);
        if (!DateTimeOffset.TryParse(
                created.StdOut.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            throw new InvalidOperationException($"Docker gave no time for the container {container}.");

        await using var archive = CreateTemporaryFile();
        // The format counts in whole seconds, so the next one is never earlier than the container.
        changes.Write(archive, time.AddSeconds(1));
        archive.Position = 0;
        List<string> arguments =
            ["--context", request.DockerContext, "cp", "-", $"{container}:{RepositoryImageRecipe.ProjectDirectory}"];
        var copied = await docker.RunDockerAsync(arguments, input: archive);
        if (copied.ExitCode != 0)
            throw new ProcessExecutionException(
                "docker", string.Join(" ", arguments), copied.StdOut, copied.StdErr, copied.ExitCode);
    }

    /// <summary><c>docker exec</c> also fails when the container is gone, and that isn't a result of the attempt.</summary>
    private static async Task RequireRunningAsync(RepositoryImagesInDocker images, string container)
    {
        var state = await images.RunAsync(["inspect", "--format", "{{.State.Running}}", container]);
        if (state.StdOut.Trim() != "true")
            throw new InvalidOperationException($"The container {container} stopped before its command was done.");
    }

    private async Task BuildAsync(RepositoryImageRequest request, ImageReport report, string reportDirectory)
    {
        var dotnet = request.Environment.ImageDotNet ??
                     throw new InvalidOperationException("The environment rules chose the shared image.");
        report.Sdks = dotnet.Sdks;
        report.RuntimesOf = dotnet.RuntimesOf;

        // Checks every value once before anything else happens. The second time only the .git line can differ.
        RepositoryImageRecipe.Create(
            dotnet, request.Solutions, request.Environment.Configuration, request.ToolsImage, false);

        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        report.ToolsImageId = await images.FindIdAsync(request.ToolsImage) ?? throw new RepositoryImageException(
            ImagePhase.Tools,
            "The shared image, which Stryker and the runner come from, isn't on this machine. Run setup first.");
        report.Tools = await images.ReadToolsAsync(request.ToolsImage);

        var folder = Directory.CreateTempSubdirectory("testmap4-image-");
        try
        {
            report.IncludesGit = WriteSource(request, folder.FullName);
            var dockerfile = RepositoryImageRecipe.Create(
                dotnet, request.Solutions, request.Environment.Configuration, request.ToolsImage, report.IncludesGit);
            var dockerfilePath = Path.Combine(folder.FullName, "Dockerfile");
            await File.WriteAllTextAsync(dockerfilePath, dockerfile);
            await File.WriteAllTextAsync(Path.Combine(reportDirectory, "Dockerfile"), dockerfile);

            foreach (var (stage, phase) in RepositoryImageRecipe.Stages)
                await BuildStageAsync(request, folder.FullName, dockerfilePath, stage, phase, report.Tools);
        }
        finally
        {
            DeleteQuietly(folder);
        }

        report.ImageId = await images.FindIdAsync(RepositoryImageName.Unchecked(request.Name));
    }

    private bool WriteSource(RepositoryImageRequest request, string folder)
    {
        try
        {
            return RepositorySourceArchive.Write(
                context.Project.DirectoryPath,
                request.Commit,
                request.Solutions,
                Path.Combine(folder, RepositoryImageRecipe.SourceArchive));
        }
        catch (Exception ex) when (ex is LibGit2Sharp.LibGit2SharpException or IOException
                                       or UnauthorizedAccessException or ArgumentException)
        {
            throw new RepositoryImageException(
                ImagePhase.Source, "The source of the commit couldn't be read.", ex.Message);
        }
    }

    /// <summary>
    /// Each stage is built by its own command, so a failure belongs to one phase. Docker's cache keeps the stages
    /// before it, and only the last one gets a name.
    /// </summary>
    private async Task BuildStageAsync(
        RepositoryImageRequest request,
        string folder,
        string dockerfilePath,
        string stage,
        string phase,
        string tools)
    {
        var isLast = stage == RepositoryImageRecipe.Stages[^1].Stage;
        List<string> arguments =
        [
            "--context", request.DockerContext, "build", "--progress", "plain", "--target", stage,
            "--label", DockerNames.VersionLabel, "--label", DockerNames.RepositoryImageLabel,
            "--file", dockerfilePath
        ];
        arguments.AddRange(isLast
            // The label stays with the image, also when the list is lost.
            ? ["--label", $"{DockerNames.ToolsLabel}={tools}", "--tag", RepositoryImageName.Unchecked(request.Name)]
            : ["--output", "type=cacheonly"]);
        arguments.Add(folder);

        context.Project.Logger?.Information("Building the image of the repository, phase {Phase}.", phase);
        var result = await docker.RunDockerAsync(arguments);
        await LogAsync(request, $"Image build, phase {phase}", result);
        if (result.ExitCode == 0) return;

        var output = result.StdOut + Environment.NewLine + result.StdErr;
        throw new RepositoryImageException(phase, phase switch
        {
            ImagePhase.Sdk => "The .NET versions for the repository couldn't be installed.",
            ImagePhase.Restore => "The packages of the repository couldn't be restored.",
            ImagePhase.Build => "The repository doesn't build.",
            _ => "Stryker and the runner couldn't be added."
        } + FirstError(output), LastLines(output));
    }

    /// <returns>The tests of the first run.</returns>
    private async Task<IReadOnlyCollection<FoundTest>> CheckAsync(
        RepositoryImageRequest request, string image, ImageReport report, string reportDirectory)
    {
        var runs = new List<IReadOnlyCollection<FoundTest>>();
        for (var number = 1; number <= ImageRules.CheckRuns; number++)
            runs.Add(await RunTestsAsync(request, image, number, ImageRules.CheckRuns, report, reportDirectory));

        var verdict = ImageRules.Check(runs);
        report.ComparedBy = verdict.ComparedBy;
        report.ChangedMethods = verdict.Changed;
        if (!verdict.Kept) throw new RepositoryImageException(ImagePhase.Check, verdict.Reason);

        report.FlakyTests = ImageRules.Flaky(runs);
        if (report.FlakyTests.Count > 0)
            context.Project.Logger?.Warning(
                "{Count} tests passed in one check run and failed in another. The first: {Test} ({Outcomes}). All are " +
                "in image-check.json.",
                report.FlakyTests.Count, report.FlakyTests[0].Test, string.Join(", ", report.FlakyTests[0].Outcomes));

        report.Kept = true;
        report.Reason = verdict.Reason;
        context.Project.Logger?.Write(
            verdict.ComparedBy == ImageVerdict.Methods ? LogEventLevel.Warning : LogEventLevel.Information,
            "The image {Image} passed its check. {Reason}", request.Name, verdict.Reason);
        return runs[0];
    }

    private async Task<IReadOnlyCollection<FoundTest>> RunTestsAsync(
        RepositoryImageRequest request,
        string image,
        int number,
        int count,
        ImageReport report,
        string reportDirectory)
    {
        var environment = request.Environment;
        // With an equals sign, a value from the repository can't be read as an option.
        List<string> arguments = ["dotnet-tests", "--run-id", request.RunId, "--solutions", SolutionNames(request)];
        if (environment.TargetFramework is { } framework) arguments.Add($"--framework={framework}");
        if (environment.Configuration is { } configuration) arguments.Add($"--configuration={configuration}");
        if (environment.Filter is { } filter) arguments.Add($"--filter={filter}");

        var results = Directory.CreateTempSubdirectory("testmap4-results-");
        try
        {
            context.Project.Logger?.Information(
                "Running the tests in the image: run {Number} of {Count}.", number, count);
            var coverage = Path.Combine(results.FullName, ContainerResults.CoverageFolder);
            var exitCode = await RunAsync(request, image, $"check-{number}", arguments, ContainerResults.CoverageFolder, archive =>
            {
                Unpack(archive, results.FullName);
                // Only for the comparison of the runs. The baseline in the database still gets both results, as in the
                // shared image: https://github.com/consulthunter/testmap/issues/90
                ContainerResults.RemoveRepeatedResults(coverage, request.RunId);
                if (number > 1) return;
                archive.Position = 0;
                UnpackIntoCheckout(archive);
            });

            var tests = new List<FoundTest>();
            var runDirectory = Path.Combine(reportDirectory, $"run-{number}");
            Directory.CreateDirectory(runDirectory);
            var files = Directory.Exists(coverage)
                ? Directory.GetFiles(coverage, "*.trx").Order(StringComparer.Ordinal).ToArray()
                : [];
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(runDirectory, Path.GetFileName(file)), true);
                tests.AddRange(ReadTests(file, number));
            }

            report.Runs.Add(new ImageReportRun
            {
                Number = number,
                ExitCode = exitCode,
                Tests = tests.DistinctBy(x => x.Name).Count(),
                Methods = tests.DistinctBy(x => x.Method).Count(),
                TestsWithoutMethod = tests.Where(x => !x.IsMethodKnown).DistinctBy(x => x.Name).Count(),
                Outcomes = tests.GroupBy(x => x.Outcome).ToDictionary(x => x.Key, x => x.Count()),
                Results = files.Select(x => $"run-{number}/{Path.GetFileName(x)}").ToList()
            });
            return tests;
        }
        finally
        {
            DeleteQuietly(results);
        }
    }

    private static IReadOnlyList<FoundTest> ReadTests(string file, int number)
    {
        try
        {
            return ContainerResults.ReadTests(file);
        }
        catch (XmlException ex)
        {
            throw new RepositoryImageException(
                ImagePhase.Check, $"Run {number} without a network left a result file that can't be read.", ex.Message);
        }
    }

    /// <summary>
    /// Runs one command of the runner in a new container, which has no network and nothing of the host mounted,
    /// and copies one result folder out of it.
    /// </summary>
    private async Task<int> RunAsync(
        RepositoryImageRequest request,
        string image,
        string part,
        IReadOnlyList<string> runnerArguments,
        string? resultFolder,
        Action<Stream> collect)
    {
        var name = $"{request.Container.Name}-{part}";
        var labels = request.Container.Labels.SelectMany(label => new[] { "--label", label });
        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        try
        {
            await images.RunAsync(
            [
                // Without "never", Docker would look for a missing image on Docker Hub, where anyone can use the name.
                "run", "-d", "--pull", "never", "--name", name, .. labels, "--network", "none", image,
                "python3", "-m", "testmap_runner", .. runnerArguments
            ]);
            var waited = await images.RunAsync(["wait", name]);
            if (!int.TryParse(waited.StdOut.Trim(), out var exitCode))
                throw new InvalidOperationException($"Docker gave no exit code for the container {name}.");

            await LogAsync(request, $"Container {name}, exit code {exitCode}",
                await docker.RunDockerAsync(["--context", request.DockerContext, "logs", name]));

            if (resultFolder != null) await CopyOutAsync(request, name, resultFolder, collect);
            return exitCode;
        }
        finally
        {
            await docker.RunDockerAsync(["--context", request.DockerContext, "rm", "-f", name]);
        }
    }

    private async Task CopyOutAsync(
        RepositoryImageRequest request, string container, string resultFolder, Action<Stream> collect)
    {
        await using var archive = CreateTemporaryFile();
        var copied = await docker.RunDockerAsync(
            [
                "--context", request.DockerContext, "cp",
                $"{container}:{RepositoryImageRecipe.ProjectDirectory}/{resultFolder}", "-"
            ],
            archive);
        if (copied.ExitCode != 0)
        {
            // A container that stopped early has no such folder. Whoever reads the results then finds none and says so.
            await LogAsync(request, $"No results from container {container}", copied);
            return;
        }

        archive.Position = 0;
        collect(archive);
    }

    private static FileStream CreateTemporaryFile()
    {
        return new FileStream(
            Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16,
            FileOptions.DeleteOnClose);
    }

    /// <summary>
    /// An interrupted run leaves its containers behind. Only the ones with all the labels of this run's containers
    /// are removed: this version's, for this workspace.
    /// </summary>
    private async Task RemoveLeftoverContainersAsync(RepositoryImageRequest request)
    {
        var filters = request.Container.Labels.SelectMany(label => new[] { "--filter", $"label={label}" });
        var listed = await docker.RunDockerAsync(
            ["--context", request.DockerContext, "ps", "--all", "--quiet", .. filters]);
        if (listed.ExitCode != 0) return;

        foreach (var id in listed.StdOut.Split(
                     ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            context.Project.Logger?.Warning(
                "Removing container '{ContainerId}', left behind on this workspace by an earlier run.", id);
            await docker.RunDockerAsync(["--context", request.DockerContext, "rm", "-f", id]);
        }
    }

    private void UnpackIntoCheckout(Stream archive)
    {
        Unpack(archive, context.Project.DirectoryPath);
    }

    private void Unpack(Stream archive, string directory)
    {
        var leftOut = ContainerResults.Unpack(archive, directory);
        if (leftOut > 0)
            context.Project.Logger?.Warning(
                "Left out {Count} entries of a container's results, because they are links or lead elsewhere.", leftOut);
    }

    private static string SolutionNames(RepositoryImageRequest request)
    {
        return string.Join(",", request.Solutions.Select(x => x[(x.LastIndexOf('/') + 1)..]).Distinct());
    }

    private static async Task LogAsync(RepositoryImageRequest request, string title, ProcessExecutionResult result)
    {
        var text = new StringBuilder($"===== {title} ({DateTimeOffset.Now:O}) =====").AppendLine();
        if (!string.IsNullOrWhiteSpace(result.StdOut)) text.AppendLine(result.StdOut);
        if (!string.IsNullOrWhiteSpace(result.StdErr)) text.AppendLine(result.StdErr);
        await File.AppendAllTextAsync(request.LogPath, text.ToString());
    }

    private static string FirstError(string output)
    {
        // Docker starts each line with the number of the step and the seconds, such as "#6 0.800 ".
        var line = output.Split('\n').Select(x => StepOfDocker().Replace(x, string.Empty).Trim())
            .FirstOrDefault(x => x.Contains("error ", StringComparison.OrdinalIgnoreCase) ||
                                 x.Contains("error:", StringComparison.OrdinalIgnoreCase));
        if (line == null) return string.Empty;
        return " " + (line.Length <= 300 ? line : line[..300] + "…");
    }

    [GeneratedRegex(@"\A#[0-9]+ (?:[0-9]+\.[0-9]+ )?")]
    private static partial Regex StepOfDocker();

    private static string LastLines(string output)
    {
        return string.Join('\n', output.Split('\n').TakeLast(40));
    }

    /// <summary>Only for the temporary folders made here.</summary>
    private void DeleteQuietly(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Project.Logger?.Warning("A temporary folder is left behind: {Message}", ex.Message);
        }
    }

    /// <param name="Entry">What the list says about exactly this image, or null.</param>
    private sealed record FoundImage(string Id, string Tools, SavedImage? Entry);

    private sealed class ImageReport
    {
        public required string Image { get; init; }
        public required string Commit { get; init; }
        public bool Kept { get; set; }

        /// <summary>False for a kept image when the limit is reached: it is used in this run and then removed.</summary>
        public bool Saved { get; set; }

        /// <summary>Whether it was there already.</summary>
        public bool Reused { get; set; }
        public string? Phase { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string? ImageId { get; set; }
        public string? ToolsImageId { get; set; }
        public string Tools { get; set; } = string.Empty;
        public long? SizeBytes { get; set; }
        public IReadOnlyList<string> Sdks { get; set; } = [];
        public IReadOnlyList<string> RuntimesOf { get; set; } = [];
        public bool IncludesGit { get; set; }

        /// <summary>Whether the full names matched, or only the methods.</summary>
        public string? ComparedBy { get; set; }

        /// <summary>Each with the number of cases in every run.</summary>
        public IReadOnlyList<ChangedMethod> ChangedMethods { get; set; } = [];

        /// <summary>Null when the check runs didn't happen, or not here: a reused image has its list in images.yaml.</summary>
        public IReadOnlyList<FlakyTest>? FlakyTests { get; set; }

        public List<ImageReportRun> Runs { get; } = [];
        public string Rules { get; } = RuleVersions.All;
    }

    private sealed class ImageReportRun
    {
        public int Number { get; init; }
        public int ExitCode { get; init; }
        public int Tests { get; init; }
        public int Methods { get; init; }

        /// <summary>Tests whose method the result file doesn't say, so that their whole name counts.</summary>
        public int TestsWithoutMethod { get; init; }

        public IReadOnlyDictionary<string, int> Outcomes { get; init; } = new Dictionary<string, int>();
        public IReadOnlyList<string> Results { get; init; } = [];
    }
}
