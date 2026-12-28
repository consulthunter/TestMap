using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TestMap.Services.TestExecution.Images;

/// <summary>The name of a repository's image: the same one for the same repository and commit.</summary>
internal static partial class RepositoryImageName
{
    private const string Prefix = DockerNames.ImagePrefix + "repo/";

    public static string Create(string owner, string repository, string commit)
    {
        if (!FullCommit().IsMatch(commit))
            throw new RepositoryImageException(ImagePhase.Recipe, "The repository has no exact commit to build from.");
        return $"{Prefix}{Part(owner)}/{Part(repository)}:{commit}";
    }

    /// <summary>What an image is called until it has passed its check. Nothing else ever uses this name.</summary>
    public static string Unchecked(string name)
    {
        return name + "-unchecked";
    }

    /// <summary>
    /// Docker allows less than GitHub does. A name that has to change also gets a piece of its hash, so that two
    /// repositories never share one.
    /// </summary>
    private static string Part(string value)
    {
        var lower = value.ToLowerInvariant();
        if (DockerPart().IsMatch(lower)) return lower;

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lower)))[..8];
        var cleaned = NotAllowed().Replace(lower, "-").Trim('-');
        return cleaned.Length == 0 ? hash : $"{cleaned}-{hash}";
    }

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")]
    private static partial Regex FullCommit();

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:\.|_|__|-+)[a-z0-9]+)*\z")]
    private static partial Regex DockerPart();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAllowed();
}
