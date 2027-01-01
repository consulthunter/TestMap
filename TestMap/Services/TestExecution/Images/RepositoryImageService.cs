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
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution.Images;

/// <summary>What an image is built from and checked with.</summary>
public sealed class RepositoryImageRequest
{
    public required string DockerContext { get; init; }

    /// <summary>The name it gets once it has passed its check.</summary>
    public required string Name { get; init; }

    public required string Commit { get; init; }

    /// <summary>The shared image, which Stryker and the coverage tools come from.</summary>
    public required string ToolsImage { get; init; }

    public required RepositoryEnvironment Environment { get; init; }

    /// <summary>What runs in its containers.</summary>
    public required PreparedPlan Prepared { get; init; }

    /// <summary>Gets the plan, and the record of each step.</summary>
    public required string StepsDirectory { get; init; }

    /// <summary>The labels of every container, and the start of its name.</summary>
    public required DockerContainerIdentity Container { get; init; }

    /// <summary>Gets everything that Docker and the containers print.</summary>
    public required string LogPath { get; init; }

    public string RunId => Prepared.RunId;

    /// <summary>What is built in it: solutions and projects, from the top of the repository.</summary>
    public IReadOnlyList<string> Targets => Environment.Choices.Tests.Select(x => x.Path).ToList();

    internal async Task LogAsync(string title, ProcessExecutionResult result)
    {
        var text = new StringBuilder($"===== {title} ({DateTimeOffset.Now:O}) =====").AppendLine();
        if (!string.IsNullOrWhiteSpace(result.StdOut)) text.AppendLine(result.StdOut);
        if (!string.IsNullOrWhiteSpace(result.StdErr)) text.AppendLine(result.StdErr);
        await File.AppendAllTextAsync(LogPath, text.ToString());
    }
}

/// <summary>The image that a repository's tests run in, after <see cref="RepositoryImageService.PrepareAsync"/>.</summary>
/// <param name="Id">
/// Docker's id. Later runs use this and never the name, which another run of TestMap can give to a new image meanwhile.
/// </param>
/// <param name="IsSaved">
/// One that isn't, because the limit is reached, is there until <see cref="RepositoryImageService.RemoveAsync"/>.
/// </param>
/// <param name="Tools">The versions of Stryker and the coverage tools that go on top of it.</param>
public sealed record PreparedImage(string Id, bool IsSaved, string Tools);

/// <summary>
/// Finds a repository's saved image, or builds one, checks it by running the tests three times without a network, and
/// saves it only if every run finds the same tests. See <see cref="ImageRules"/> for the decisions.
/// </summary>
public sealed partial class RepositoryImageService(ProjectContext context, IDockerCli docker, MachineService machine)
{
    private const long BytesPerGb = 1_000_000_000;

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
    public async Task<(PreparedImage Image, TestsRun Tests)> PrepareAsync(RepositoryImageRequest request)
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
            var tools = report.Tools = await ReadToolsAsync(request, images);
            var found = await FindAsync(request, images, saved);
            if (found?.Entry is { } entry)
            {
                var run = await UseSavedAsync(request, entry, report, reportDirectory);
                report.Saved = true;
                return (new PreparedImage(entry.ImageId, true, tools), run);
            }

            if (found == null)
            {
                await BuildAsync(request, report, reportDirectory);
                var run = await CheckNewAsync(request, images, list, report, reportDirectory);
                return (new PreparedImage(report.ImageId!, report.Saved, tools), run);
            }

            // It takes its space already, so the limit has no say here.
            DescribeUnlisted(request, found, report);
            var tests = await CheckAsync(request, found.Id, report, reportDirectory);
            report.SizeBytes = await images.ReadOwnSizeAsync(request.Name);
            await AddToListAsync(request, tests.Found, list, report);
            report.Saved = true;
            return (new PreparedImage(found.Id, true, tools), tests.Run);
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
        var tools = await ReadToolsAsync(request, images);
        var found = await FindAsync(request, images, saved);
        return found?.Entry == null ? null : new PreparedImage(found.Id, true, tools);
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
        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        var name = RepositoryImageName.Unchecked(request.Name);
        foreach (var layer in ToolLayer.All.Select(x => RepositoryImageName.With(name, x)))
            if (await images.FindIdAsync(layer) is { } layerId)
                await WarnAsync(layer, images.RemoveAsync(layer, layerId));
        await WarnAsync(name, images.RemoveAsync(name, id));

        async Task WarnAsync(string image, Task<string?> removal)
        {
            if (await removal is { } problem)
                context.Project.Logger?.Warning("The image {Image} is left behind: {Problem}", image, problem);
        }
    }

    /// <summary>
    /// The versions of the tools that the layers on top of the image have, or will have. Without the shared image, those
    /// that are there already stay in use.
    /// </summary>
    private static async Task<string> ReadToolsAsync(RepositoryImageRequest request, RepositoryImagesInDocker images)
    {
        if (await images.FindIdAsync(request.ToolsImage) != null)
        {
            var shared = await images.ReadToolsAsync(request.ToolsImage);
            var missing = ToolLayer.All.SelectMany(x => x.Tools).Select(x => x.Package)
                .Where(x => !shared.Split(", ").Any(y => y.StartsWith(x + " ", StringComparison.Ordinal))).ToList();
            return missing.Count == 0
                ? string.Join(", ", ToolLayer.All.Select(x => x.VersionsIn(shared)))
                : throw new RepositoryImageException(
                    ImagePhase.Tools,
                    $"The shared image doesn't say which version it has of {string.Join(", ", missing)}. Run setup to build it again.");
        }

        var layers = new List<string>();
        foreach (var layer in ToolLayer.All)
            layers.Add(await images.ReadToolsAsync(RepositoryImageName.With(request.Name, layer)));
        return layers.All(x => x.Length > 0)
            ? string.Join(", ", layers)
            : throw new RepositoryImageException(
                ImagePhase.Tools,
                "The shared image, which Stryker and the coverage tools come from, isn't on this machine. Run setup first.");
    }

    /// <summary>
    /// The image under this name, with its entry when the list has it. Null when a new one has to be built. An image
    /// of the same commit that was made in another way ends the repository's run, unless the config allows a new one.
    /// </summary>
    private async Task<FoundImage?> FindAsync(
        RepositoryImageRequest request, RepositoryImagesInDocker images, IReadOnlyList<SavedImage> saved)
    {
        if (await images.FindIdAsync(request.Name) is { } id)
            return new FoundImage(id, saved.FirstOrDefault(x => x.Image == request.Name && x.ImageId == id));

        var mayRebuild = context.Project.Config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged;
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
    private async Task<TestsRun> UseSavedAsync(
        RepositoryImageRequest request, SavedImage entry, ImageReport report, string reportDirectory)
    {
        context.Project.Logger?.Information(
            "Using the saved image {Image}, from {SavedAt}.", request.Name, entry.SavedAtUtc);
        report.Reused = true;
        report.ImageId = entry.ImageId;
        report.Sdks = entry.Sdks;
        report.RuntimesOf = entry.RuntimesOf;

        var (tests, run) = await RunTestsAsync(request, entry.ImageId, 1, 1, report, reportDirectory);
        if (HashMethods(tests) != entry.TestMethodsSha256)
            throw new RepositoryImageException(
                ImagePhase.Check,
                $"The saved image gives other tests than when it was saved: {CountMethods(tests)} test methods, and " +
                $"{entry.TestMethods} then.");
        report.Kept = true;
        report.Reason = $"The image was saved on {entry.SavedAtUtc}, and one run found the same {entry.TestMethods} test methods.";
        return run;
    }

    /// <summary>An image that the list doesn't have, for example because the list was deleted. It is checked again.</summary>
    private void DescribeUnlisted(RepositoryImageRequest request, FoundImage found, ImageReport report)
    {
        context.Project.Logger?.Information(
            "The image {Image} is there, but not in the list of saved images. Checking it again.", request.Name);
        report.Reused = true;
        report.ImageId = found.Id;
        report.Sdks = request.Environment.ImageDotNet!.Sdks;
        report.RuntimesOf = request.Environment.ImageDotNet.RuntimesOf;
    }

    /// <summary>
    /// Checks an image that was just built, and saves it if there is room. Only then does it get its real name, so a
    /// name never leads to an image that is about to go, and one that had the name before keeps it.
    /// </summary>
    private async Task<TestsRun> CheckNewAsync(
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
            var (tests, run) = await CheckAsync(request, report.ImageId!, report, reportDirectory);
            if (!await HasRoomAsync(request, images, list, report))
            {
                _unsavedId = report.ImageId;
                isInUse = true;
                return run;
            }

            await images.RunAsync(["tag", report.ImageId!, request.Name]);
            await AddToListAsync(request, tests, list, report);
            report.Saved = true;
            return run;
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

    /// <summary>
    /// Runs the tests of an attempt, or of the baseline of one method: in a new container of the image, with only the
    /// changed files put in. The results are in the checkout afterwards.
    /// </summary>
    /// <param name="testProject">The path in the container. Its packages are restored when a project file changed.</param>
    internal async Task<TestsRun> RunTestsAsync(
        RepositoryImageRequest request, PreparedImage image, WorkspaceChanges changes, string testProject)
    {
        await using var container = await StartAsync(request, image.Id, PlanSteps.Tests, changes, testProject);
        var run = await TestsRun.RunAsync(request.Prepared, container.RunAsync);
        await container.CollectAsync(PlanWriter.CoverageFolder, UnpackIntoCheckout);
        return run;
    }

    /// <summary>Only builds a project, and gives the exit code.</summary>
    internal async Task<int> BuildProjectAsync(
        RepositoryImageRequest request, PreparedImage image, WorkspaceChanges changes, string project)
    {
        await using var container = await StartAsync(request, image.Id, PlanSteps.Build, changes, project);
        return (await container.RunAsync(PlanSteps.Build, [])).ExitCode;
    }

    /// <summary>
    /// Merges the coverage files that a test run left in the checkout, in the layer that has the tools for it. The changed
    /// files go in too, since the lines of a file are read again there.
    /// </summary>
    internal async Task<StepRecord> MergeCoverageAsync(
        RepositoryImageRequest request, PreparedImage image, TestsRun tests, WorkspaceChanges? changes)
    {
        var layer = await PrepareLayerAsync(request, image, ToolLayer.Coverage);
        await using var container = await StartAsync(request, layer, PlanSteps.Merge, changes, null);
        await container.CopyInAsync(context.Project.DirectoryPath, tests.CoverageFiles());
        var record = await container.RunAsync(PlanSteps.Merge, []);
        await container.CollectAsync(PlanWriter.CoverageFolder, UnpackIntoCheckout);
        return record;
    }

    /// <summary>Runs Stryker in the layer that has it. Its reports are in the checkout afterwards.</summary>
    /// <param name="testProject">As for the tests. Null for a baseline of the whole repository.</param>
    internal async Task<StepRecord> RunMutationAsync(
        RepositoryImageRequest request, PreparedImage image, WorkspaceChanges? changes = null, string? testProject = null)
    {
        var layer = await PrepareLayerAsync(request, image, ToolLayer.Mutation);
        await using var container = await StartAsync(request, layer, PlanSteps.Mutation, changes, testProject);
        var record = await container.RunAsync(PlanSteps.Mutation, []);
        await container.CollectAsync(PlanWriter.MutationFolder, UnpackIntoCheckout);
        return record;
    }

    private async Task<ImageContainer> StartAsync(
        RepositoryImageRequest request, string image, string part, WorkspaceChanges? changes, string? testProject)
    {
        await docker.EnsureDockerContextReadyAsync(request.DockerContext);
        await RemoveLeftoverContainersAsync(request);
        var work = part == PlanSteps.Mutation ? MachineWork.Mutation : MachineWork.Build;
        var lease = await machine.EnterAsync(request.DockerContext, work, request.RunId, part);
        return await ImageContainer.StartAsync(context, docker, request, image, part, lease, changes, testProject);
    }

    /// <summary>
    /// The layer with these tools on top of this image. It is built when it isn't there, is on another image, or has
    /// other versions than the shared image. That takes a second or two, and no network.
    /// </summary>
    /// <returns>Its id.</returns>
    private async Task<string> PrepareLayerAsync(RepositoryImageRequest request, PreparedImage image, ToolLayer layer)
    {
        await docker.EnsureDockerContextReadyAsync(request.DockerContext);
        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        var under = image.IsSaved ? request.Name : RepositoryImageName.Unchecked(request.Name);
        var name = RepositoryImageName.With(under, layer);
        var versions = layer.VersionsIn(image.Tools);
        if (await images.FindIdAsync(name) is { } id &&
            await images.ReadLabelAsync(name, DockerNames.LayerUnderLabel) == image.Id &&
            await images.ReadToolsAsync(name) == versions) return id;

        if (await images.FindIdAsync(under) != image.Id)
            throw new InvalidOperationException($"{under} is gone from Docker, or is another image now.");
        if (!RepositoryImageRecipe.IsSafeImage(request.ToolsImage))
            throw new InvalidOperationException("The name of the shared image in the config has characters that no image name has.");
        var folder = Directory.CreateTempSubdirectory("testmap4-layer-");
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(folder.FullName, "Dockerfile"), layer.Dockerfile(under, request.ToolsImage));
            await using var lease = await machine.EnterAsync(
                request.DockerContext, MachineWork.Build, request.RunId, $"image-{layer.Name}");
            var result = await docker.RunDockerAsync(
            [
                "--context", request.DockerContext, "build", "--progress", "plain", "--network", "none",
                "--label", DockerNames.VersionLabel, "--label", DockerNames.RepositoryImageLabel,
                "--label", $"{DockerNames.ToolsLabel}={versions}", "--label", $"{DockerNames.LayerUnderLabel}={image.Id}",
                "--tag", name, folder.FullName
            ]);
            await request.LogAsync($"Image build, layer {layer.Name}", result);
            if (result.ExitCode != 0)
                throw new RepositoryImageException(
                    ImagePhase.Tools,
                    $"The tools for the {layer.Name} layer couldn't be added.{FirstError(result.StdOut + result.StdErr)}",
                    LastLines(result.StdOut + Environment.NewLine + result.StdErr));
            context.Project.Logger?.Information("Built the layer {Image} with {Tools}.", name, versions);
            return await images.FindIdAsync(name) ?? throw new InvalidOperationException($"Docker built {name}, and it isn't there.");
        }
        finally
        {
            DeleteQuietly(folder);
        }
    }

    private async Task BuildAsync(RepositoryImageRequest request, ImageReport report, string reportDirectory)
    {
        var dotnet = request.Environment.ImageDotNet ??
                     throw new InvalidOperationException("The environment rules chose the shared image.");
        report.Sdks = dotnet.Sdks;
        report.RuntimesOf = dotnet.RuntimesOf;

        // Checks every value once before anything else happens. The second time only the .git line can differ.
        RepositoryImageRecipe.Create(
            dotnet, request.Targets, request.Environment.Configuration, false);

        var images = new RepositoryImagesInDocker(docker, request.DockerContext);
        var folder = Directory.CreateTempSubdirectory("testmap4-image-");
        try
        {
            report.IncludesGit = WriteSource(request, folder.FullName);
            var dockerfile = RepositoryImageRecipe.Create(
                dotnet, request.Targets, request.Environment.Configuration, report.IncludesGit);
            var dockerfilePath = Path.Combine(folder.FullName, "Dockerfile");
            await File.WriteAllTextAsync(dockerfilePath, dockerfile);
            await File.WriteAllTextAsync(Path.Combine(reportDirectory, "Dockerfile"), dockerfile);

            foreach (var (stage, phase) in RepositoryImageRecipe.Stages)
                await BuildStageAsync(request, folder.FullName, dockerfilePath, stage, phase);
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
                request.Targets,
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
        string phase)
    {
        var isLast = stage == RepositoryImageRecipe.Stages[^1].Stage;
        List<string> arguments =
        [
            "--context", request.DockerContext, "build", "--progress", "plain", "--target", stage,
            "--label", DockerNames.VersionLabel, "--label", DockerNames.RepositoryImageLabel,
            "--file", dockerfilePath
        ];
        arguments.AddRange(isLast
            ? ["--tag", RepositoryImageName.Unchecked(request.Name)]
            : ["--output", "type=cacheonly"]);
        arguments.Add(folder);

        context.Project.Logger?.Information("Building the image of the repository, phase {Phase}.", phase);
        ProcessExecutionResult result;
        await using (await machine.EnterAsync(request.DockerContext, MachineWork.Build, request.RunId, $"image-{stage}"))
            result = await docker.RunDockerAsync(arguments);
        await request.LogAsync($"Image build, phase {phase}", result);
        if (result.ExitCode == 0) return;

        var output = result.StdOut + Environment.NewLine + result.StdErr;
        throw new RepositoryImageException(phase, phase switch
        {
            ImagePhase.Sdk => "The .NET versions for the repository couldn't be installed.",
            ImagePhase.Restore => "The packages of the repository couldn't be restored.",
            _ => "The repository doesn't build."
        } + FirstError(output), LastLines(output));
    }

    /// <returns>The first run.</returns>
    private async Task<(IReadOnlyCollection<FoundTest> Found, TestsRun Run)> CheckAsync(
        RepositoryImageRequest request, string image, ImageReport report, string reportDirectory)
    {
        var all = new List<(IReadOnlyCollection<FoundTest> Found, TestsRun Run)>();
        for (var number = 1; number <= ImageRules.CheckRuns; number++)
            all.Add(await RunTestsAsync(request, image, number, ImageRules.CheckRuns, report, reportDirectory));
        var runs = all.Select(x => x.Found).ToList();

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
        return all[0];
    }

    private async Task<(IReadOnlyCollection<FoundTest> Found, TestsRun Run)> RunTestsAsync(
        RepositoryImageRequest request,
        string image,
        int number,
        int count,
        ImageReport report,
        string reportDirectory)
    {
        var results = Directory.CreateTempSubdirectory("testmap4-results-");
        try
        {
            context.Project.Logger?.Information(
                "Running the tests in the image: run {Number} of {Count}.", number, count);
            TestsRun run;
            await using (var container = await StartAsync(request, image, $"check-{number}", null, null))
            {
                run = await TestsRun.RunAsync(request.Prepared, container.RunAsync);
                await container.CollectAsync(PlanWriter.CoverageFolder, archive =>
                {
                    Unpack(archive, results.FullName);
                    if (number > 1) return;
                    archive.Position = 0;
                    UnpackIntoCheckout(archive);
                });
            }

            // Only for the comparison of the runs. The baseline in the database still gets both results, as in the
            // shared image: https://github.com/consulthunter/testmap/issues/90
            var repeated = run.RepeatedResults();
            var coverage = Path.Combine(results.FullName, PlanWriter.CoverageFolder);
            var tests = new List<FoundTest>();
            var runDirectory = Path.Combine(reportDirectory, $"run-{number}");
            Directory.CreateDirectory(runDirectory);
            var files = Directory.Exists(coverage)
                ? Directory.GetFiles(coverage, "*.trx")
                    .Where(x => !repeated.Contains($"{PlanWriter.CoverageFolder}/{Path.GetFileName(x)}"))
                    .Order(StringComparer.Ordinal).ToArray()
                : [];
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(runDirectory, Path.GetFileName(file)), true);
                tests.AddRange(ReadTests(file, number));
            }

            report.Runs.Add(new ImageReportRun
            {
                Number = number,
                ExitCode = (run.Second ?? run.First).ExitCode,
                Tests = tests.DistinctBy(x => x.Name).Count(),
                Methods = tests.DistinctBy(x => x.Method).Count(),
                TestsWithoutMethod = tests.Where(x => !x.IsMethodKnown).DistinctBy(x => x.Name).Count(),
                Outcomes = tests.GroupBy(x => x.Outcome).ToDictionary(x => x.Key, x => x.Count()),
                Results = files.Select(x => $"run-{number}/{Path.GetFileName(x)}").ToList()
            });
            return (tests, run);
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
    private sealed record FoundImage(string Id, SavedImage? Entry);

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

        /// <summary>What goes on top of it, each in a layer of its own.</summary>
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
