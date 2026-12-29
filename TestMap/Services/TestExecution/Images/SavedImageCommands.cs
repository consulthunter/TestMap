using System.Formats.Tar;
using System.Globalization;
using System.Text.Json;

namespace TestMap.Services.TestExecution.Images;

/// <summary>What the <c>images</c> commands do: show, remove, export and import the saved images of this machine.</summary>
public sealed class SavedImageCommands(IDockerCli docker, string context, SavedImageList list, TextWriter output)
{
    /// <summary>An unchecked image younger than this may belong to a run that is still going.</summary>
    private static readonly TimeSpan UncheckedAge = TimeSpan.FromDays(1);

    private const long LargestManifest = 16 * 1024 * 1024;

    private readonly RepositoryImagesInDocker _images = new(docker, context);

    public async Task ListAsync()
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var saved = await list.ReadAsync();
        var present = await _images.ListAsync();
        var ids = NamesToIds(present);

        output.WriteLine($"{"Repository",-40} {"Commit",-12} {"Tests",6} {"Flaky",6} {"Size",9}  {"Saved",-20} State");
        foreach (var image in saved)
        {
            var state = !ids.TryGetValue(image.Image, out var id) ? "gone from Docker"
                : id != image.ImageId ? "changed since, is checked again when it is used"
                : "ready";
            output.WriteLine(
                $"{image.Repository,-40} {Start(image.Commit),-12} {image.Tests,6} {image.Flaky.Count,6} {Gigabytes(image.SizeBytes),9}  {image.SavedAtUtc,-20} {state}");
        }

        var listed = saved.Select(x => x.Image).ToHashSet();
        foreach (var image in present.Where(x => x.Name == null || !listed.Contains(x.Name)))
            output.WriteLine($"{image.Name ?? image.Id}: {DescribeUnlisted(image)}");

        output.WriteLine();
        output.WriteLine(
            $"{saved.Count} saved, {Gigabytes(saved.Where(x => ids.ContainsKey(x.Image)).Sum(x => x.SizeBytes))} on top of " +
            $"the .NET image. Docker shares equal layers, so they take less. List: {list.Path}");
    }

    /// <summary>
    /// Without a choice, removes what nothing uses any more: images without a name, unchecked ones that a run left
    /// behind, and older ones of a commit that has a newer image. Shows it first, and removes only when told to.
    /// </summary>
    /// <param name="repository">Every image of this repository, as owner/name.</param>
    /// <param name="all">Every saved image.</param>
    /// <returns>Whether everything that was chosen is gone.</returns>
    public async Task<bool> PruneAsync(string? repository, bool all, bool remove)
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var saved = await list.ReadAsync();
        var present = await _images.ListAsync();
        var chosen = Choose(present, repository, all).ToList();
        var gone = saved.Where(x => present.All(y => y.Name != x.Image)).Select(x => x.Image).ToList();

        foreach (var (image, reason) in chosen) output.WriteLine($"{image.Name ?? image.Id}: {reason}");
        foreach (var name in gone) output.WriteLine($"{name}: only in the list, gone from Docker");
        if (chosen.Count + gone.Count == 0)
        {
            output.WriteLine("Nothing to remove.");
            return true;
        }

        if (!remove)
        {
            output.WriteLine($"{chosen.Count} images and {gone.Count} entries of the list would go. Add --yes to remove them.");
            return true;
        }

        var removed = new List<string>(gone);
        var kept = 0;
        foreach (var (image, _) in chosen)
        {
            if (await _images.RemoveAsync(image.Name ?? image.Id) is { } problem)
            {
                kept++;
                output.WriteLine($"Not removed: {image.Name ?? image.Id}. {problem}");
            }
            else if (image.Name != null)
            {
                removed.Add(image.Name);
            }
        }

        await list.RemoveAsync(removed);
        output.WriteLine(
            $"Removed {chosen.Count - kept} images. The layers of a build stay in Docker's build cache until " +
            "`docker builder prune`.");
        return kept == 0;
    }

    /// <summary>Writes the image to a file, and its entry beside it. Both are needed to import it.</summary>
    public async Task ExportAsync(string repository, string? commit, string file)
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var found = (await list.ReadAsync())
            .Where(x => x.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase) &&
                        x.Commit.StartsWith(commit ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (found.Count != 1)
            throw new InvalidOperationException(found.Count == 0
                ? $"No saved image of {repository} is in the list {list.Path}."
                : $"{found.Count} saved images of {repository} fit. Name the commit, or prune the older ones.");

        var image = found[0];
        if (await _images.FindIdAsync(image.Image) != image.ImageId)
            throw new InvalidOperationException($"{image.Image} is gone from Docker, or isn't the image that was checked.");

        var path = Path.GetFullPath(file);
        if (File.Exists(path) || File.Exists(EntryPath(path)))
            throw new InvalidOperationException($"{path} or its .yaml file is there already.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await _images.RunAsync(["image", "save", "--output", path, image.Image]);
        await File.WriteAllTextAsync(EntryPath(path), SavedImageList.Write([image]));
        output.WriteLine($"Wrote {image.Image} to {path}, {Gigabytes(new FileInfo(path).Length)}, and its entry beside it.");
        output.WriteLine("It holds other people's code and packages, so don't publish it.");
    }

    /// <summary>
    /// Loads an exported image. The file could hold any image under any name, so it is looked through first: it has to
    /// hold exactly the one that its entry names.
    /// </summary>
    public async Task ImportAsync(string file)
    {
        var path = Path.GetFullPath(file);
        if (!File.Exists(path) || !File.Exists(EntryPath(path)))
            throw new InvalidOperationException($"{path} or its .yaml file is missing.");
        var entries = SavedImageList.Read(await File.ReadAllTextAsync(EntryPath(path)));
        if (entries is not [{ } entry] || !RepositoryImageName.IsKept(entry.Image) ||
            !entry.Image.Contains($":{entry.Commit}-", StringComparison.Ordinal))
            throw new InvalidDataException("The entry beside the file doesn't describe one saved image.");
        var names = ReadNames(path);
        if (!names.SetEquals([entry.Image]))
            throw new InvalidDataException($"The file should hold only {entry.Image}. It names {names.Count} images.");

        await docker.EnsureDockerContextReadyAsync(context);
        if (await _images.FindIdAsync(entry.Image) != null)
            throw new InvalidOperationException($"{entry.Image} is on this machine already.");
        await _images.RunAsync(["image", "load", "--input", path]);
        var loaded = (await _images.ListAsync()).FirstOrDefault(x => x.Name == entry.Image) ??
                     throw new InvalidDataException(
                         $"Docker loaded the file, but it has no image {entry.Image} with TestMap's labels.");

        // Docker can give the same image another id on another machine.
        await list.AddAsync(entry with { ImageId = loaded.Id });
        output.WriteLine($"Loaded {entry.Image}, with {entry.Tests} tests, saved on {entry.SavedAtUtc}.");
    }

    private IEnumerable<(DockerImage Image, string Reason)> Choose(
        IReadOnlyList<DockerImage> present, string? repository, bool all)
    {
        var prefix = repository?.Split('/') is [var owner, var name]
            ? RepositoryImageName.ForRepository(owner, name) + ":"
            : null;
        if (repository != null && prefix == null)
            throw new ArgumentException("A repository is written as owner/name.", nameof(repository));

        var newest = present
            .Where(x => x.Name != null && RepositoryImageName.IsKept(x.Name))
            .GroupBy(x => RepositoryImageName.WithoutFingerprint(x.Name!))
            .Select(x => x.MaxBy(y => y.CreatedAt)!.Name)
            .ToHashSet();
        foreach (var image in present)
        {
            if (image.Name != null && RepositoryImageName.IsUnchecked(image.Name))
            {
                // Never one that could belong to a run, whatever was asked for.
                if (image.CreatedAt < DateTimeOffset.UtcNow - UncheckedAge)
                    yield return (image, "left behind by a run that ended early");
            }
            else if (image.Name == null)
            {
                yield return (image, "replaced by a newer build");
            }
            else if (all || (prefix != null && image.Name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                yield return (image, "chosen");
            }
            else if (prefix == null && !newest.Contains(image.Name))
            {
                yield return (image, RepositoryImageName.IsKept(image.Name)
                    ? "a newer image of the same commit is there"
                    : "from an earlier TestMap 4, which used other names");
            }
        }
    }

    private static string DescribeUnlisted(DockerImage image)
    {
        if (image.Name == null) return "replaced by a newer build";
        return RepositoryImageName.IsUnchecked(image.Name)
            ? "not checked: a run is making it, or ended early"
            : "not in the list, is checked again when it is used";
    }

    /// <summary>Every image name in an archive of <c>docker save</c>, from both places where Docker reads them.</summary>
    private static HashSet<string> ReadNames(string path)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var file = File.OpenRead(path);
        using var reader = new TarReader(file);
        while (reader.GetNextEntry() is { } entry)
        {
            var name = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
            if (name is not ("manifest.json" or "index.json" or "repositories") || entry.DataStream == null) continue;
            if (entry.Length > LargestManifest) throw new InvalidDataException($"{name} in the file is too large.");
            using var document = JsonDocument.Parse(entry.DataStream);
            var root = document.RootElement;
            switch (name)
            {
                case "manifest.json":
                    foreach (var image in root.EnumerateArray())
                        if (image.TryGetProperty("RepoTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
                            names.UnionWith(tags.EnumerateArray().Select(x => x.GetString() ?? string.Empty));
                    break;
                case "index.json":
                    foreach (var image in root.GetProperty("manifests").EnumerateArray())
                        if (image.TryGetProperty("annotations", out var annotations) &&
                            annotations.TryGetProperty("io.containerd.image.name", out var full))
                            names.Add(ShortName(full.GetString() ?? string.Empty));
                    break;
                default:
                    foreach (var image in root.EnumerateObject())
                        names.UnionWith(image.Value.EnumerateObject().Select(tag => $"{image.Name}:{tag.Name}"));
                    break;
            }
        }

        return names;
    }

    private static string ShortName(string name)
    {
        const string hub = "docker.io/";
        return name.StartsWith(hub, StringComparison.Ordinal) ? name[hub.Length..] : name;
    }

    private static Dictionary<string, string> NamesToIds(IEnumerable<DockerImage> images)
    {
        return images.Where(x => x.Name != null).DistinctBy(x => x.Name).ToDictionary(x => x.Name!, x => x.Id);
    }

    private static string EntryPath(string path)
    {
        return path + ".yaml";
    }

    private static string Start(string commit)
    {
        return commit.Length <= 12 ? commit : commit[..12];
    }

    private static string Gigabytes(long bytes)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e9:0.00} GB");
    }
}
