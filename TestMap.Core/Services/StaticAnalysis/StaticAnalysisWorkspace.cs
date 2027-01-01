using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace TestMap.Services.StaticAnalysis;

public sealed class StaticAnalysisWorkspace : IStaticAnalysisWorkspace, IDisposable
{
    private MSBuildWorkspace _workspace;
    private readonly Dictionary<string, Task<Solution>> _solutionsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Project>> _projectsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Solution, Solution> _chosen = new();
    private readonly List<string> _workspaceFailures = new();
    private IReadOnlyDictionary<string, string> _frameworks = new Dictionary<string, string>();

    // What restore was run for, and what it left on disk. That survives ResetWorkspace, so restore runs again
    // only when the files are gone or another build replaced them.
    private readonly RestoredPackages _restored = new();

    // Also survives ResetWorkspace. A later restore of the same path that works takes it out.
    private readonly HashSet<string> _unreachable = new(StringComparer.OrdinalIgnoreCase);

    private readonly GlobalJsonSdkPins _sdkPins = new();
    private readonly SemaphoreSlim _pinGate = new(1);

    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromMinutes(5);

    public StaticAnalysisWorkspace()
    {
        _workspace = CreateWorkspace();
    }

    public IReadOnlyList<string> WorkspaceFailures => _workspaceFailures;

    public IReadOnlyList<IgnoredSdkPin> IgnoredSdkPins => _sdkPins.Ignored;

    public IReadOnlyCollection<string> UnreachablePackages => _unreachable;

    public void ClearWorkspaceFailures()
    {
        _workspaceFailures.Clear();
    }

    public void ReadFor(IReadOnlyDictionary<string, string> frameworks)
    {
        _frameworks = frameworks.ToDictionary(
            x => NormalizePath(x.Key), x => x.Value, StringComparer.OrdinalIgnoreCase);
        _chosen.Clear();
    }

    public async Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default)
    {
        var normalizedPath = NormalizePath(solutionPath);
        if (!_solutionsByPath.TryGetValue(normalizedPath, out var solutionTask))
        {
            solutionTask = OpenSanitizedSolutionAsync(normalizedPath, cancellationToken);
            _solutionsByPath[normalizedPath] = solutionTask;
        }

        return Choose(await solutionTask);
    }

    public async Task<Project> OpenProjectAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        var normalizedProjectPath = NormalizePath(projectPath);

        foreach (var solutionTask in _solutionsByPath.Values)
        {
            if (Find(Choose(await solutionTask), normalizedProjectPath) is { } cachedProject) return cachedProject;
        }

        // Opening a project also loads the projects it references, and MSBuildWorkspace refuses
        // to load any of them a second time. Serve one that is already loaded from the workspace.
        if (!_projectsByPath.ContainsKey(normalizedProjectPath))
        {
            var loaded = _workspace.CurrentSolution;
            if (Find(loaded, normalizedProjectPath) != null)
                return Find(Choose(RemoveAnalyzerReferences(loaded)), normalizedProjectPath)!;
        }

        if (!_projectsByPath.TryGetValue(normalizedProjectPath, out var projectTask))
        {
            projectTask = OpenSanitizedProjectAsync(normalizedProjectPath, cancellationToken);
            _projectsByPath[normalizedProjectPath] = projectTask;
        }

        return Choose(await projectTask);
    }

    public async Task<Project> RefreshProjectAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        ResetWorkspace();
        var normalizedProjectPath = NormalizePath(projectPath);
        var projectTask = OpenSanitizedProjectAsync(normalizedProjectPath, cancellationToken);
        _projectsByPath[normalizedProjectPath] = projectTask;
        return Choose(await projectTask);
    }

    public void Dispose()
    {
        _workspace.Dispose();
        _pinGate.Dispose();
    }

    private MSBuildWorkspace CreateWorkspace()
    {
        // WPF and Windows Forms projects load on Linux only with this property. Windows needs nothing.
        var workspace = OperatingSystem.IsWindows()
            ? MSBuildWorkspace.Create()
            : MSBuildWorkspace.Create(new Dictionary<string, string> { ["EnableWindowsTargeting"] = "true" });
        workspace.RegisterWorkspaceFailedHandler(args =>
        {
            _workspaceFailures.Add($"{args.Diagnostic.Kind}: {args.Diagnostic.Message}");
        });

        return workspace;
    }

    private void ResetWorkspace()
    {
        _workspace.Dispose();
        _workspace = CreateWorkspace();
        _solutionsByPath.Clear();
        _projectsByPath.Clear();
        _chosen.Clear();
        _workspaceFailures.Clear();
    }

    private Project Choose(Project project)
    {
        return Find(Choose(project.Solution), project.FilePath) ?? project;
    }

    /// <summary>The same solution each time, because every other one would be compiled again.</summary>
    private Solution Choose(Solution solution)
    {
        if (!_chosen.TryGetValue(solution, out var chosen))
            _chosen[solution] = chosen = ProjectFrameworks.Choose(solution, _frameworks);
        return chosen;
    }

    private static Project? Find(Solution solution, string? projectPath)
    {
        return solution.Projects.FirstOrDefault(project =>
            string.Equals(project.FilePath, projectPath, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private async Task<Solution> OpenSanitizedSolutionAsync(string solutionPath, CancellationToken cancellationToken)
    {
        var solution = await LoadAsync(
            solutionPath,
            () => _workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken),
            cancellationToken);
        return RemoveAnalyzerReferences(solution);
    }

    private async Task<Project> OpenSanitizedProjectAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var project = await LoadAsync(
            projectPath,
            () => _workspace.OpenProjectAsync(projectPath, cancellationToken: cancellationToken),
            cancellationToken);
        var solution = RemoveAnalyzerReferences(project.Solution);
        return solution.GetProject(project.Id) ?? project;
    }

    /// <summary>
    /// Restores and opens a solution or project, also when its global.json asks for an SDK that isn't
    /// installed. The file is changed only while the workspace reads the projects, not during the
    /// restore, which can take minutes.
    /// </summary>
    private async Task<T> LoadAsync<T>(string path, Func<Task<T>> openAsync, CancellationToken cancellationToken)
    {
        var pins = await _sdkPins.FindUnusableAsync(path, cancellationToken);
        await EnsureRestoredAsync(path, pins.Count > 0, cancellationToken);
        if (pins.Count == 0) return await openAsync();

        await _pinGate.WaitAsync(cancellationToken);
        try
        {
            using (GlobalJsonSdkPins.Suspend(pins))
                return await openAsync();
        }
        finally
        {
            _pinGate.Release();
        }
    }

    /// <summary>
    /// Restores NuGet packages before the path is first opened. A PackageReference resolves to a
    /// metadata reference only through obj/project.assets.json, so an unrestored tree yields a
    /// compilation carrying the targeting pack alone: project references still bind, but every
    /// package type -- Assert above all -- is an unknown identifier. Analysis that reads symbols
    /// silently degrades to syntax against such a compilation, so restore runs before the workspace
    /// snapshot everything else is served from.
    ///
    /// It runs again when its files are gone: the rollback after each attempt deletes every obj folder.
    /// The solution is restored then, because that does all of its projects at once.
    ///
    /// Restore is enrichment, never a gate. A repository that cannot restore -- no network, a
    /// private feed, an unsupported SDK -- is recorded as a workspace failure and opened anyway,
    /// which is exactly the behaviour that existed before this ran at all.
    ///
    /// dotnet picks its SDK by the global.json above the working directory, so a repository that asks
    /// for a missing SDK is restored from outside.
    /// </summary>
    private async Task EnsureRestoredAsync(string path, bool ignoreSdkPin, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return;

        if (_restored.SolutionOf(path) is { } solution && _restored.IsNeeded(path))
            await RestoreAsync(solution, ignoreSdkPin, cancellationToken);
        if (_restored.IsNeeded(path)) await RestoreAsync(path, ignoreSdkPin, cancellationToken);
    }

    private async Task RestoreAsync(string path, bool ignoreSdkPin, CancellationToken cancellationToken)
    {
        _unreachable.Remove(path);
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"restore \"{path}\"" +
                            (OperatingSystem.IsWindows() ? string.Empty : " -p:EnableWindowsTargeting=true"),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = ignoreSdkPin
                    ? Path.GetTempPath()
                    : Path.GetDirectoryName(path) ?? Environment.CurrentDirectory
            };

            // MSBuildLocator points these at the Roslyn host's MSBuild. A child dotnet that
            // inherits them loads that MSBuild instead of its own and fails to resolve the NuGet
            // SDK (MSB4237), so the child must discover its own toolchain.
            startInfo.Environment.Remove("MSBUILD_EXE_PATH");
            startInfo.Environment.Remove("MSBuildExtensionsPath");
            startInfo.Environment.Remove("MSBuildSDKsPath");

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                _workspaceFailures.Add($"Restore skipped: could not start dotnet for '{path}'.");
                return;
            }

            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RestoreTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                _unreachable.Add(path);
                _workspaceFailures.Add(
                    $"Restore timed out after {RestoreTimeout.TotalMinutes:0} minutes for '{path}'.");
                return;
            }

            if (process.ExitCode != 0)
            {
                var detail = (await stderr).Trim();
                if (detail.Length == 0) detail = (await stdout).Trim();
                if (IsUnreachable(detail)) _unreachable.Add(path);
                _workspaceFailures.Add(
                    $"Restore failed for '{path}' (exit {process.ExitCode}): {Truncate(detail)}");
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _workspaceFailures.Add($"Restore failed for '{path}': {exception.Message}");
        }
        finally
        {
            _restored.Record(path);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(true);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NotSupportedException
                or System.ComponentModel.Win32Exception)
        {
            // The process already exited or cannot be killed; nothing further to do.
        }
    }

    /// <summary>NuGet's errors for a feed that doesn't answer. A package that doesn't exist has another one.</summary>
    internal static bool IsUnreachable(string output)
    {
        return output.Contains("NU1301", StringComparison.Ordinal) ||
               output.Contains("Unable to load the service index", StringComparison.OrdinalIgnoreCase);
    }

    private static string Truncate(string value)
    {
        return value.Length <= 500 ? value : value[..500] + "...";
    }

    private static Solution RemoveAnalyzerReferences(Solution solution)
    {
        foreach (var project in solution.Projects)
            if (project.AnalyzerReferences.Any())
                solution = solution.WithProjectAnalyzerReferences(project.Id, []);

        return solution;
    }
}
