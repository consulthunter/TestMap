using TestMap.Models.Code;
using TestMap.Rules.TestExecution;

namespace TestMap.Services.TestExecution;

internal static class BuildTestDockerCommandFactory
{
    public static string ResolveDockerContext(
        string configuredContext,
        bool requiresWindows,
        DockerRuntimePathMapper pathMapper)
    {
        return TestExecutionDecisionEngine.DecideDockerContext(configuredContext, requiresWindows, pathMapper).Value;
    }

    public static bool SolutionSetRequiresWindows(IEnumerable<CSharpProjectModel> solutionProjects)
    {
        return bool.Parse(TestExecutionDecisionEngine.DecideSolutionWindowsRequirement(solutionProjects).Value);
    }

    public static string? TryResolveCommonBaselineTestFramework(IEnumerable<CSharpProjectModel> solutionProjects)
    {
        var decision = TestExecutionDecisionEngine.DecideCommonBaselineTestFramework(solutionProjects);
        return string.IsNullOrWhiteSpace(decision.Value) ? null : decision.Value;
    }

    public static string? ChoosePreferredTargetFramework(CSharpProjectModel project)
    {
        var decision = TestExecutionDecisionEngine.DecidePreferredTargetFramework(project);
        return string.IsNullOrWhiteSpace(decision.Value) ? null : decision.Value;
    }

    public static string ResolveCoverageCollectorArgument(CoverageCollectorType collectorType)
    {
        return TestExecutionDecisionEngine.DecideCoverageCollectorArgument(collectorType).Value;
    }

    public static string CreateBaselineBuildArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runId,
        IReadOnlyCollection<string> solutionFilenames,
        string windowsNetwork = "")
    {
        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet-build --run-id {Quote(runId)} --solutions {Quote(string.Join(",", solutionFilenames))}",
            windowsNetwork);
    }

    public static string CreateBaselineTestsArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runId,
        IReadOnlyCollection<string> solutionFilenames,
        string? targetFramework,
        string windowsNetwork = "")
    {
        var frameworkArgs = string.IsNullOrWhiteSpace(targetFramework)
            ? string.Empty
            : $" --framework {Quote(targetFramework)}";

        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet-tests --run-id {Quote(runId)} --solutions {Quote(string.Join(",", solutionFilenames))}{frameworkArgs}",
            windowsNetwork);
    }

    public static string CreateBaselineMutationArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runId,
        IReadOnlyCollection<string> solutionFilenames,
        int strykerConcurrency,
        string windowsNetwork = "")
    {
        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet-stryker --run-id {Quote(runId)} --solutions {Quote(string.Join(",", solutionFilenames))}{StrykerConcurrencyArgs(strykerConcurrency)}",
            windowsNetwork);
    }

    public static string CreateTargetedTestsArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runId,
        string containerProjectPath,
        string? targetFramework,
        string? collector,
        string windowsNetwork = "")
    {
        var frameworkArgs = string.IsNullOrWhiteSpace(targetFramework)
            ? string.Empty
            : $" --framework {Quote(targetFramework)}";
        var collectorArgs = string.IsNullOrWhiteSpace(collector)
            ? string.Empty
            : $" --collector {Quote(collector)}";

        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet-test-project --run-id {Quote(runId)} --project {Quote(containerProjectPath)}{frameworkArgs}{collectorArgs}",
            windowsNetwork);
    }

    public static string CreateTargetedMutationArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runId,
        string containerSourceProjectPath,
        string containerTestProjectPath,
        string? targetFramework,
        int strykerConcurrency,
        string windowsNetwork = "")
    {
        var frameworkArgs = string.IsNullOrWhiteSpace(targetFramework)
            ? string.Empty
            : $" --target-framework {Quote(targetFramework)}";

        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet-stryker-project --run-id {Quote(runId)} --report-name {Quote(Path.GetFileNameWithoutExtension(containerSourceProjectPath))} --project {Quote(containerSourceProjectPath)} --test-project {Quote(containerTestProjectPath)}{frameworkArgs}{StrykerConcurrencyArgs(strykerConcurrency)}",
            windowsNetwork);
    }

    /// <summary>
    /// Runner flag for Stryker's test-session concurrency; omitted when not positive so
    /// Stryker falls back to its own default.
    /// </summary>
    public static string StrykerConcurrencyArgs(int strykerConcurrency)
    {
        return strykerConcurrency > 0
            ? $" --stryker-concurrency {strykerConcurrency}"
            : string.Empty;
    }

    public static string CreateDotnetPassthroughArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        IReadOnlyList<string> dotnetArgs,
        string? containerWorkingDirectory,
        string windowsNetwork = "")
    {
        var workingDirectoryArg = string.IsNullOrWhiteSpace(containerWorkingDirectory)
            ? string.Empty
            : $" --working-directory {Quote(containerWorkingDirectory)}";
        var dotnetArgumentText = string.Join(" ", dotnetArgs.Select(Quote));

        return CreateRunnerArgs(
            dockerContext,
            container,
            mount,
            imageName,
            $"dotnet{workingDirectoryArg} {dotnetArgumentText}",
            windowsNetwork);
    }

    private static string CreateRunnerArgs(
        string dockerContext,
        DockerContainerIdentity container,
        string mount,
        string imageName,
        string runnerArguments,
        string windowsNetwork = "")
    {
        var isWindowsContext = IsWindowsContext(dockerContext);
        var pythonCommand = isWindowsContext
            ? DockerRuntimePathMapper.WindowsPythonCommand
            : "python3";
        var networkArgs = isWindowsContext
            ? CreateNetworkArgs(windowsNetwork)
            : string.Empty;
        return $"--context {dockerContext} run -d {string.Join(" ", container.RunArguments)}{networkArgs} {mount} {imageName} {pythonCommand} -m testmap_runner {runnerArguments}";
    }

    private static bool IsWindowsContext(string dockerContext)
    {
        return dockerContext.Contains(DockerRuntimePathMapper.WindowsContextName, StringComparison.OrdinalIgnoreCase);
    }

    private static string Quote(string value)
    {
        return DockerCommandRunner.QuoteDockerArgument(value);
    }

    private static string CreateNetworkArgs(string windowsNetwork)
    {
        return string.IsNullOrWhiteSpace(windowsNetwork)
            ? string.Empty
            : $" --network={windowsNetwork.Trim()}";
    }

}
