namespace TestMap.Services.TestExecution;

public class DockerRuntimePathMapper
{
    public const string LinuxProjectRoot = "/app/project";
    public const string WindowsProjectRoot = @"C:\app\project";
    public const string WindowsPythonCommand = @"C:\Python312\python.exe";
    public const string WindowsContextName = "desktop-windows";
    public const string LinuxContextName = "desktop-linux";

    public string GetContainerPath(string hostPath, string projectDirectory, string dockerContext)
    {
        var relativePath = TryGetRelativePathInsideProject(
            Path.GetFullPath(hostPath),
            Path.GetFullPath(projectDirectory));
        if (relativePath == null)
            throw new InvalidOperationException($"Path '{hostPath}' is outside the mounted project directory.");

        return IsWindowsContext(dockerContext)
            ? $@"{WindowsProjectRoot}\{relativePath.Replace('/', '\\')}"
            : $"{LinuxProjectRoot}/{relativePath.Replace('\\', '/')}";
    }

    /// <summary>The top of the repository in a container.</summary>
    public string GetProjectRoot(string dockerContext)
    {
        return IsWindowsContext(dockerContext) ? WindowsProjectRoot : LinuxProjectRoot;
    }

    /// <summary>
    /// The Docker context for the system a repository needs. A configured context is kept unless it is for the
    /// other system.
    /// </summary>
    public string ResolveContext(string configuredContext, bool requiresWindows)
    {
        if (requiresWindows) return WindowsContextName;

        return string.IsNullOrWhiteSpace(configuredContext) || IsWindowsContext(configuredContext)
            ? LinuxContextName
            : configuredContext;
    }

    public bool IsWindowsContext(string dockerContext)
    {
        return dockerContext.Contains(WindowsContextName, StringComparison.OrdinalIgnoreCase);
    }

    public string ResolveExpectedOs(string dockerContext)
    {
        return IsWindowsContext(dockerContext) ? "windows" : "linux";
    }

    private static string? TryGetRelativePathInsideProject(string fullPath, string projectRoot)
    {
        var relativePath = Path.GetRelativePath(projectRoot, fullPath);
        if (relativePath == ".") return string.Empty;
        if (Path.IsPathFullyQualified(relativePath) ||
            relativePath.StartsWith("..", StringComparison.Ordinal) &&
            (relativePath.Length == 2 || Path.DirectorySeparatorChar == relativePath[2] ||
             Path.AltDirectorySeparatorChar == relativePath[2]))
            return null;

        return relativePath;
    }
}
