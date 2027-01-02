using TestMap.App;
using TestMap.Models.Configuration.Runtime;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// The repository's tests that passed in one check run of its image and failed in another, as <c>images.yaml</c> has them.
/// The rule is <c>flaky-test</c>.
/// </summary>
/// <param name="names">Each with its assembly and class, and the shown name of a case or the name of its method.</param>
/// <param name="wasLookedFor">False when nobody ran the tests three times, as in the shared image. Then none is known.</param>
public sealed class KnownFlakyTests(IReadOnlyCollection<string> names, bool wasLookedFor)
{
    public static KnownFlakyTests None { get; } = new([], false);

    public bool WasLookedFor { get; } = wasLookedFor;

    public bool IsEmpty => names.Count == 0;

    /// <summary>Those of the image of this commit that was saved last.</summary>
    public static Task<KnownFlakyTests> LoadAsync(ProjectContext context)
    {
        return LoadAsync(
            context.Project.Config.RuntimeConfig.FilePaths, $"{context.Project.Owner}/{context.Project.RepoName}",
            context.VerifiedBaseCommit ?? context.Project.Commit ?? string.Empty);
    }

    /// <param name="repository">With its owner: <c>owner/name</c>.</param>
    public static async Task<KnownFlakyTests> LoadAsync(FilePathConfig paths, string repository, string commit)
    {
        var images = await SavedImageList.For(paths).ReadAsync();
        var image = images
            .Where(x => x.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase) &&
                        x.Commit.Equals(commit, StringComparison.OrdinalIgnoreCase) && x.CheckRuns > 0)
            .MaxBy(x => x.SavedAtUtc, StringComparer.Ordinal);
        return new KnownFlakyTests(image?.Flaky ?? [], image != null);
    }

    /// <summary>Whether the method, or one case of it, is one of them.</summary>
    /// <param name="typeName">With its namespace and outer types, and dots between all of them.</param>
    public bool Contains(string typeName, string methodName)
    {
        return names.Any(name =>
        {
            // "<assembly> <class>.<method>", or "<assembly> <class> <shown name>", where a runner shows either the name of the
            // method or the whole one, with the arguments of a case.
            var text = name.Replace('+', '.');
            var arguments = text.IndexOf('(');
            if (arguments >= 0) text = text[..arguments];
            return text.TrimEnd().EndsWith($" {typeName}.{methodName}", StringComparison.Ordinal) ||
                   text.TrimEnd().EndsWith($" {typeName} {methodName}", StringComparison.Ordinal);
        });
    }
}
