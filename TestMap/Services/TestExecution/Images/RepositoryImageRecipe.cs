using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// Writes the Dockerfile of a repository's image.
///
/// The repository and its CI are other people's text. So each value is checked against a short list of
/// characters before it goes in, a command never passes through a shell when it holds such a value, and anything
/// else ends the build. Comments and labels hold nothing from the repository.
/// </summary>
internal static partial class RepositoryImageRecipe
{
    public const string ProjectDirectory = "/app/project";
    public const string SourceArchive = "source.tar";

    /// <summary>The stages, in the order they are built, with the phase that a failure is reported as.</summary>
    public static readonly IReadOnlyList<(string Stage, string Phase)> Stages =
    [
        ("sdk", ImagePhase.Sdk),
        ("restored", ImagePhase.Restore),
        ("built", ImagePhase.Build),
        ("ready", ImagePhase.Tools)
    ];

    /// <summary>The same image that the shared one starts from.</summary>
    internal const string BaseImage =
        "mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60";

    internal const string BaseSdk = "10.0.405";

    /// <summary>
    /// Part of the fingerprint. Raise it when TestMap calls the runner in another way or reads its results in
    /// another way, since a saved image has the runner of its day in it. A change to the text below needs nothing.
    /// </summary>
    private const int RunnerVersion = 1;

    /// <summary>The first line that <see cref="Create"/> adds to the .NET image. What comes after it is the repository's own.</summary>
    internal const string FirstLine = $"ENV DOTNET_ROOT={DotNetDirectory}";

    private const string DotNetDirectory = "/usr/share/dotnet";

    private static readonly JsonSerializerOptions Json = new()
    {
        // The values are checked already, and the default would write a plus sign as a code.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <param name="solutions">From the top of the repository, with forward slashes.</param>
    /// <param name="toolsImage">The shared image, which Stryker, the coverage tools and the runner come from.</param>
    public static string Create(
        ImageDotNet dotnet,
        IReadOnlyList<string> solutions,
        string? configuration,
        string toolsImage,
        bool includesGit)
    {
        foreach (var sdk in dotnet.Sdks.Concat(dotnet.RuntimesOf))
            Require(ImageRules.IsExactSdk(sdk), "The SDK version");
        Require(dotnet.Sdks.Count > 0, "The SDK version");
        Require(solutions.Count > 0, "The list of solutions");
        foreach (var solution in solutions) Require(IsSafePath(solution), "The path of a solution");
        if (configuration != null) Require(SafeConfiguration().IsMatch(configuration), "The build configuration");
        Require(SafeImage().IsMatch(toolsImage), "The name of the shared image in the config");
        return Write(dotnet, solutions, configuration, toolsImage, includesGit);
    }

    /// <summary>
    /// Twelve characters that stand for everything the recipe says, the exact .NET image included. The name of the
    /// shared image isn't part of it, and neither is its id: that one is new after every build, also when the tools in
    /// it are the same. <c>images.yaml</c> has it.
    /// </summary>
    public static string Fingerprint(
        ImageDotNet dotnet,
        IReadOnlyList<string> solutions,
        string? configuration,
        bool includesGit)
    {
        // Nothing is run here, so an unsafe value is no danger. Create refuses it before the image is built.
        var text = $"{RunnerVersion}\n{Write(dotnet, solutions, configuration, string.Empty, includesGit)}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
    }

    private static string Write(
        ImageDotNet dotnet,
        IReadOnlyList<string> solutions,
        string? configuration,
        string toolsImage,
        bool includesGit)
    {
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');

        Line("# Written by TestMap. Each stage is one phase of the build.");
        Line($"FROM {BaseImage} AS sdk");
        Line(FirstLine);
        Line("# A test runs on the .NET it was built for. If that isn't here, on the next newer one.");
        Line("ENV DOTNET_ROLL_FORWARD=Major");
        Line("# The audit compares old packages with today's list, and a warning can stop a restore.");
        Line("ENV NuGetAudit=false");
        Line("ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1");
        if (!includesGit)
        {
            Line("# There is no .git here, so nothing should look for one.");
            Line("ENV EnableSourceControlManagerQueries=false");
        }

        Line("RUN apt-get update && apt-get install -y python3 && rm -rf /var/lib/apt/lists/*");
        AddDotNet(dotnet, Line);

        Line();
        Line("FROM sdk AS restored");
        Line($"ADD {SourceArchive} {ProjectDirectory}/");
        Line($"WORKDIR {ProjectDirectory}");
        // The configuration of the CI comes last, because the test runs use that one.
        var configurations = Configurations(configuration);
        foreach (var solution in solutions)
        foreach (var one in configurations)
            Line(Run(["dotnet", "restore", solution, .. one == null ? Array.Empty<string>() : [$"-p:Configuration={one}"]]));

        Line();
        Line("FROM restored AS built");
        foreach (var solution in solutions)
        foreach (var one in configurations)
            Line(Run(["dotnet", "build", solution, "--nologo", .. one == null ? Array.Empty<string>() : ["--configuration", one]]));

        Line();
        Line("FROM built AS ready");
        Line("# Last, so that a new version of the tools replaces only this.");
        Line($"COPY --from={toolsImage} /root/.dotnet/tools /root/.dotnet/tools");
        Line($"COPY --from={toolsImage} /app/runner /app/runner");
        Line("ENV PATH=\"${PATH}:/root/.dotnet/tools\" PYTHONPATH=/app/runner/src");
        Line("# The containers have no network, so a source that doesn't answer is no error.");
        Line("ENV RestoreIgnoreFailedSources=true");
        return text.ToString();
    }

    /// <summary>A path that is safe as an argument: plain characters, inside the repository, and no option.</summary>
    internal static bool IsSafePath(string path)
    {
        return SafePath().IsMatch(path) &&
               path.Split('/').All(part => part.Length > 0 && part != "." && part != ".." && !part.StartsWith('-'));
    }

    /// <summary>Mutation testing builds Debug, whatever the CI tests, so both are compiled.</summary>
    private static IReadOnlyList<string?> Configurations(string? configuration)
    {
        return configuration == null || configuration.Equals("Debug", StringComparison.OrdinalIgnoreCase)
            ? [null]
            : [null, configuration];
    }

    private static void AddDotNet(ImageDotNet dotnet, Action<string> line)
    {
        var commands = new List<string>();
        foreach (var version in dotnet.Sdks.Where(x => x != BaseSdk)) commands.Add(Install(version));
        foreach (var version in dotnet.RuntimesOf.Where(x => x != BaseSdk))
        {
            commands.Add(Install(version));
            commands.Add($"rm -rf {DotNetDirectory}/sdk/{version}");
        }

        // Otherwise dotnet would take this one, which is newer than what the repository asks for.
        if (!dotnet.Sdks.Contains(BaseSdk)) commands.Add($"rm -rf {DotNetDirectory}/sdk/{BaseSdk}");
        if (commands.Count == 0) return;

        line("RUN wget -q https://dot.net/v1/dotnet-install.sh -O /tmp/dotnet-install.sh \\");
        line("    && chmod +x /tmp/dotnet-install.sh \\");
        foreach (var command in commands) line($"    && {command} \\");
        line("    && rm /tmp/dotnet-install.sh");
    }

    /// <summary>The last option keeps an older SDK from replacing the <c>dotnet</c> program itself.</summary>
    private static string Install(string version)
    {
        return $"/tmp/dotnet-install.sh --version {version} --install-dir {DotNetDirectory} --skip-non-versioned-files";
    }

    private static string Run(IReadOnlyList<string> command)
    {
        return "RUN " + JsonSerializer.Serialize(command, Json);
    }

    private static void Require(bool isSafe, string what)
    {
        // The value itself stays out of the message, which ends up in logs and tables.
        if (!isSafe)
            throw new RepositoryImageException(
                ImagePhase.Recipe,
                $"{what} is missing or has characters that TestMap doesn't put into a Dockerfile.");
    }

    [GeneratedRegex(@"\A[A-Za-z0-9 ._+()/-]{1,300}\z")]
    private static partial Regex SafePath();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}\z")]
    private static partial Regex SafeConfiguration();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._/:@-]{0,254}\z")]
    private static partial Regex SafeImage();
}
