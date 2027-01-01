using System.Security.Cryptography;
using System.Text;

namespace TestMap.Services.TestExecution;

/// <summary>
/// Names and labels of everything this major version creates in Docker. Version 3 uses names without
/// the version, so both can be installed and run on one machine without replacing each other's images
/// or removing each other's containers.
/// </summary>
internal static class DockerNames
{
    public const string ImagePrefix = "testmap4/";

    /// <summary>
    /// On every image and container of this version. Cleaning up selects by it, never by name.
    /// </summary>
    public const string VersionLabel = "testmap.version=4";

    /// <summary>On every image that holds a repository. Such an image is never pushed anywhere.</summary>
    public const string RepositoryImageLabel = "testmap.role=repository-image";

    /// <summary>
    /// On the shared validation image: the versions of its tools. And on a layer that has some of them, on top of a
    /// repository's image.
    /// </summary>
    public const string ToolsLabel = "testmap.tools";

    /// <summary>On such a layer: the id of the image that it is on.</summary>
    public const string LayerUnderLabel = "testmap.layer-on";

    private const string ContainerPrefix = "testmap4-";
    private const string RoleLabel = "testmap.role";
    private const string WorkspaceLabel = "testmap.workspace";

    /// <summary>
    /// The container of one build, test or mutation run. The run id is new for each run, so a name is
    /// never shared, not even by two repositories with the same name.
    /// </summary>
    public static DockerContainerIdentity ForValidationRun(string repositoryName, string runId, string workspacePath)
    {
        return new DockerContainerIdentity(
            ContainerPrefix + Sanitize($"{repositoryName}-{runId}".ToLowerInvariant()),
            CreateLabels("validation", workspacePath));
    }

    public static DockerContainerIdentity ForAgentRun(string toolId, string attemptId, string workspacePath)
    {
        return new DockerContainerIdentity(
            $"{ContainerPrefix}{Sanitize(toolId)}-{attemptId}-{Guid.NewGuid().ToString("N")[..8]}",
            CreateLabels("agent", workspacePath));
    }

    /// <summary>
    /// <c>docker ps</c> arguments that list a container's leftovers: the ones with all of its labels.
    /// </summary>
    public static string CreateListArguments(string dockerContext, DockerContainerIdentity container)
    {
        var filters = string.Join(" ", container.Labels.Select(label => $"--filter label={label}"));
        return $"--context {dockerContext} ps --all --quiet {filters}";
    }

    private static IReadOnlyList<string> CreateLabels(string role, string workspacePath)
    {
        return [VersionLabel, $"{RoleLabel}={role}", $"{WorkspaceLabel}={CreateWorkspaceKey(workspacePath)}"];
    }

    /// <summary>
    /// A workspace belongs to one running TestMap at a time, so a container that still carries its key
    /// is left over from an interrupted run. The path itself stays out of the label.
    /// </summary>
    private static string CreateWorkspaceKey(string workspacePath)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspacePath));
        if (OperatingSystem.IsWindows()) path = path.ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }

    private static string Sanitize(string value)
    {
        var chars = value.Select(c => char.IsAsciiLetterOrDigit(c) || "-_.".Contains(c) ? c : '-').ToArray();
        return new string(chars).Trim('-');
    }
}

public sealed record DockerContainerIdentity(string Name, IReadOnlyList<string> Labels)
{
    /// <summary>The <c>docker run</c> arguments that name and label the container.</summary>
    public IReadOnlyList<string> RunArguments => ["--name", Name, .. Labels.SelectMany(label => new[] { "--label", label })];
}
