using System.Globalization;

namespace TestMap.Services.TestExecution.Images;

/// <summary>What the <c>images</c> commands do: show, remove, export and import the saved images of this machine.</summary>
public sealed class SavedImageCommands(IDockerCli docker, string context, SavedImageList list, TextWriter output)
{
    /// <summary>An unchecked image younger than this may belong to a run that is still going.</summary>
    private static readonly TimeSpan UncheckedAge = TimeSpan.FromDays(1);

    private readonly RepositoryImagesInDocker _images = new(docker, context);

    public async Task ListAsync()
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var saved = await list.ReadAsync();
        var present = await _images.ListAsync();
        var ids = NamesToIds(present);

        output.WriteLine($"{"Repository",-40} {"Commit",-12} {"Fingerprint",-12} {"Tests",6} {"Flaky",6} {"Size",9}  {"Saved",-20} State");
        foreach (var image in saved)
        {
            var state = !ids.TryGetValue(image.Image, out var id) ? "gone from Docker"
                : id != image.ImageId ? "changed since, is checked again when it is used"
                : "ready";
            output.WriteLine(
                $"{image.Repository,-40} {Start(image.Commit),-12} {RepositoryImageName.FingerprintOf(image.Image),-12} {image.Tests,6} {CountFlaky(image),6} {Gigabytes(image.SizeBytes),9}  {image.SavedAtUtc,-20} {state}");
        }

        var listed = saved.Select(x => x.Image).ToHashSet();
        foreach (var image in present.Where(x => x.Name == null || !listed.Contains(x.Name)).Where(x => !IsLayerOfListed(x)))
            output.WriteLine($"{image.Name ?? image.Id}: {DescribeUnlisted(image)}");

        bool IsLayerOfListed(DockerImage image)
        {
            return image.Name != null && RepositoryImageName.UnderLayer(image.Name) is { } under && listed.Contains(under);
        }

        output.WriteLine();
        output.WriteLine(
            $"{saved.Count} saved, {Gigabytes(saved.Where(x => ids.ContainsKey(x.Image)).Sum(x => x.SizeBytes))} on top of " +
            $"the .NET image. Docker shares equal layers, so they take less. List: {list.Path}");
    }

    /// <summary>
    /// Without a choice, removes what nothing uses any more: unchecked images that a run left behind, and older ones of a
    /// commit that has a newer image. Shows it first, and removes only when told to. An image whose name isn't one of
    /// TestMap's stays, whatever its labels say.
    /// </summary>
    /// <param name="repository">Every image of this repository, as owner/name.</param>
    /// <param name="all">Every image of a repository.</param>
    /// <returns>Whether everything that was chosen is gone.</returns>
    public async Task<bool> PruneAsync(string? repository, bool all, bool remove)
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var saved = await list.ReadAsync();
        var present = await _images.ListAsync();
        var choices = await ChooseAsync(present, saved, repository, all);
        // A layer goes before the image that it is on.
        var chosen = choices.Where(x => x.Goes).OrderBy(x => !IsLayer(x.Image)).ToList();
        var gone = saved.Where(x => present.All(y => y.Name != x.Image)).Select(x => x.Image).ToList();

        foreach (var (image, reason, goes) in choices)
            output.WriteLine($"{image.Name ?? image.Id}: {(goes ? string.Empty : "stays, ")}{reason}");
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
        foreach (var (image, _, _) in chosen)
        {
            if (await _images.RemoveAsync(image.Name!, image.Id) is { } problem)
            {
                kept++;
                output.WriteLine($"Not removed: {image.Name}. {problem}");
            }
            else
            {
                removed.Add(image.Name!);
            }
        }

        await list.RemoveAsync(removed);
        output.WriteLine(
            $"Removed {chosen.Count - kept} images. The layers of a build stay in Docker's build cache, which all builds " +
            "on this machine share.");
        return kept == 0;
    }

    /// <summary>Writes the image to a file, and its entry beside it. Both are needed to import it.</summary>
    /// <param name="commit">The start of the commit, or null for any.</param>
    /// <param name="fingerprint">The start of the fingerprint, or null for any.</param>
    public async Task ExportAsync(string repository, string? commit, string? fingerprint, string file)
    {
        await docker.EnsureDockerContextReadyAsync(context);
        var found = (await list.ReadAsync())
            .Where(x => x.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase) &&
                        x.Commit.StartsWith(commit ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                        RepositoryImageName.FingerprintOf(x.Image)
                            .StartsWith(fingerprint ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (found.Count != 1)
            throw new InvalidOperationException(found.Count == 0
                ? $"No such image of {repository} is in the list {list.Path}."
                : $"{found.Count} saved images of {repository} fit. Choose one with --commit or --fingerprint: " +
                  string.Join(", ", found.Select(x => $"{Start(x.Commit)} {RepositoryImageName.FingerprintOf(x.Image)}")) + ".");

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
    /// Loads an exported image. The file could hold any image under any name, so Docker never gets it: it gets a copy of
    /// its checked parts, which holds exactly the one image that the entry names. See <see cref="ImageArchive"/>.
    /// </summary>
    public async Task ImportAsync(string file)
    {
        var path = Path.GetFullPath(file);
        if (!File.Exists(path) || !File.Exists(EntryPath(path)))
            throw new InvalidOperationException($"{path} or its .yaml file is missing.");
        var entries = SavedImageList.Read(await File.ReadAllTextAsync(EntryPath(path)));
        if (entries is not [{ } entry] || !RepositoryImageName.IsKept(entry.Image) ||
            !entry.Image.StartsWith(PrefixOf(entry.Repository) + entry.Commit + "-", StringComparison.Ordinal))
            throw new InvalidDataException("The entry beside the file doesn't describe one saved image.");

        var folder = Directory.CreateTempSubdirectory("testmap4-import-");
        try
        {
            var copy = Path.Combine(folder.FullName, "image.tar");
            IReadOnlySet<string> ids;
            await using (var source = File.OpenRead(path))
            await using (var destination = File.Create(copy))
                ids = ImageArchive.CopyChecked(
                    source, destination, entry.Image, [DockerNames.VersionLabel, DockerNames.RepositoryImageLabel]);
            if (!ids.Contains(entry.ImageId))
                throw new InvalidDataException(
                    $"The image in the file isn't the one that its entry describes, which has the id {entry.ImageId}.");

            await docker.EnsureDockerContextReadyAsync(context);
            if (await _images.FindIdAsync(entry.Image) != null)
                throw new InvalidOperationException($"{entry.Image} is on this machine already.");
            await _images.RunAsync(["image", "load", "--input", copy]);

            var loaded = await _images.FindIdAsync(entry.Image);
            if (loaded == null || !ids.Contains(loaded))
                throw new InvalidDataException(
                    $"Docker loaded the file, but {entry.Image} isn't the image in it. It has the id {loaded ?? "of none"}.");
            await list.AddAsync(entry with { ImageId = loaded });
            output.WriteLine($"Loaded {entry.Image}, with {entry.Tests} tests, saved on {entry.SavedAtUtc}.");
            if (loaded != entry.ImageId)
                output.WriteLine(
                    $"This Docker gives it another id, {loaded}, because it stores images in another way. The content is the same.");
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static string PrefixOf(string repository)
    {
        return repository.Split('/') is [var owner, var name]
            ? RepositoryImageName.ForRepository(owner, name) + ":"
            : throw new ArgumentException("A repository is written as owner/name.", nameof(repository));
    }

    private async Task<IReadOnlyList<Choice>> ChooseAsync(
        IReadOnlyList<DockerImage> present, IReadOnlyList<SavedImage> saved, string? repository, bool all)
    {
        var prefix = repository == null ? null : PrefixOf(repository);

        var choices = new List<Choice>();
        foreach (var image in present.OrderBy(IsLayer))
        {
            if (image.Name is not { } name || !RepositoryImageName.IsOwn(name))
            {
                if (prefix == null) choices.Add(new Choice(image, DescribeForeign(image), false));
            }
            else if (prefix != null && !name.StartsWith(prefix, StringComparison.Ordinal))
            {
                // Not asked for.
            }
            else if (RepositoryImageName.UnderLayer(name) is { } under)
            {
                // These come last, so the choice about the image itself is made.
                if (present.All(x => x.Name != under)) choices.Add(new Choice(image, "the image that it was on is gone", true));
                else if (choices.Any(x => x.Image.Name == under && x.Goes))
                    choices.Add(new Choice(image, "goes with the image that it is on", true));
            }
            else if (RepositoryImageName.IsUnchecked(name))
            {
                // Never one that could belong to a run, whatever was asked for.
                var goes = await _images.ReadNamedAtAsync(name) < DateTimeOffset.UtcNow - UncheckedAge;
                choices.Add(new Choice(
                    image, goes ? "left behind by a run that ended early" : "a run may be making it", goes));
            }
            else if (all || prefix != null)
            {
                choices.Add(new Choice(image, "chosen", true));
            }
            else if (RepositoryImageName.IsEarlier(name))
            {
                choices.Add(new Choice(image, "from an earlier TestMap 4. Nothing uses it, and --repository removes it", false));
            }
            else if (await HasNewerAsync(image, present, saved))
            {
                choices.Add(new Choice(image, "a newer image of the same commit is there", true));
            }
        }

        return choices;
    }

    /// <summary>Only when both times are known: of two that could be equally old, both stay.</summary>
    private async Task<bool> HasNewerAsync(
        DockerImage image, IReadOnlyList<DockerImage> present, IReadOnlyList<SavedImage> saved)
    {
        var others = present.Where(x =>
            x.Name != null && x.Name != image.Name && RepositoryImageName.IsKept(x.Name) &&
            RepositoryImageName.WithoutFingerprint(x.Name) == RepositoryImageName.WithoutFingerprint(image.Name!)).ToList();
        if (others.Count == 0) return false;

        var own = await SavedAtAsync(image, saved);
        foreach (var other in others)
            if (await SavedAtAsync(other, saved) > own)
                return true;
        return false;
    }

    private async Task<DateTimeOffset?> SavedAtAsync(DockerImage image, IReadOnlyList<SavedImage> saved)
    {
        var entry = saved.FirstOrDefault(x => x.Image == image.Name && x.ImageId == image.Id);
        return entry != null && DateTimeOffset.TryParse(
            entry.SavedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : await _images.ReadNamedAtAsync(image.Name!);
    }

    private static string DescribeForeign(DockerImage image)
    {
        return image.Name == null
            ? "it has no name, so it could be anyone's"
            : "its name isn't one of TestMap's: something built on a repository's image, or a copy";
    }

    /// <summary>Without check runs nobody looked for flaky tests, which isn't the same as finding none.</summary>
    private static string CountFlaky(SavedImage image)
    {
        return image.CheckRuns == 0 ? "-" : image.Flaky.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static string DescribeUnlisted(DockerImage image)
    {
        if (image.Name == null || !RepositoryImageName.IsOwn(image.Name)) return DescribeForeign(image);
        if (IsLayer(image)) return "tools on top of a repository's image";
        if (RepositoryImageName.IsEarlier(image.Name)) return "from an earlier TestMap 4, nothing uses it";
        return RepositoryImageName.IsUnchecked(image.Name)
            ? "not checked: a run is making or using it, or ended early"
            : "not in the list, is checked again when it is used";
    }

    private static bool IsLayer(DockerImage image)
    {
        return image.Name != null && RepositoryImageName.UnderLayer(image.Name) != null;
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

    private sealed record Choice(DockerImage Image, string Reason, bool Goes);
}
