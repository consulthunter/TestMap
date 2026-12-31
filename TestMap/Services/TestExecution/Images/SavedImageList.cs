using System.Text;
using TestMap.Models.Configuration.Runtime;
using TestMap.Services.Targets;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.EventEmitters;
using YamlDotNet.Serialization.NamingConventions;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// The list of saved images: <c>images.yaml</c> beside the targets. It describes the images of this machine, so git
/// ignores it. Docker says whether an image is still there; the list says what is known about it.
/// </summary>
public sealed class SavedImageList(string path)
{
    public const string FileName = "images.yaml";

    private const int SchemaVersion = 1;
    private const string Header = "# The saved images of this machine, and what was collected in them. TestMap writes it: see \"Saved images\" in Docs/SETUP.md.\n";

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    /// <summary>For one reading or writing, which another one holds up only for a moment.</summary>
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(5);

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .DisableAliases()
        .WithEventEmitter(next => new ExactText(next))
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>Beside the targets, or in the output folder when the config names no targets.</summary>
    public static SavedImageList For(FilePathConfig paths)
    {
        var folder = string.IsNullOrWhiteSpace(paths.TargetFilePath)
            ? paths.OutputDirPath
            : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(paths.TargetFilePath));
        return new SavedImageList(System.IO.Path.Combine(folder ?? string.Empty, FileName));
    }

    public async Task<IReadOnlyList<SavedImage>> ReadAsync()
    {
        if (!File.Exists(Path)) return [];
        var yaml = await RetryAsync(ShortWait, async () =>
        {
            // Whoever replaces the file meanwhile shouldn't fail because of this.
            await using var file = new FileStream(
                Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        });
        return Read(yaml);
    }

    /// <summary>
    /// Adds the image, in place of an older entry with the same name. The databases of that one stay in the list, so that they
    /// can be found and removed.
    /// </summary>
    public Task AddAsync(SavedImage image)
    {
        return ChangeAsync(images =>
        {
            var earlier = images.Where(x => x.Image == image.Image).SelectMany(x => x.Databases);
            return images.Where(x => x.Image != image.Image).Append(image with
            {
                Databases = earlier.Concat(image.Databases).DistinctBy(x => x.Folder).ToList()
            });
        });
    }

    /// <summary>Adds a database to the image that it was collected in.</summary>
    /// <returns>False when the list doesn't have that image any more.</returns>
    public async Task<bool> AddDatabaseAsync(string image, SavedDatabase database)
    {
        var isAdded = false;
        await ChangeAsync(images => images.Select(x =>
        {
            if (x.Image != image || x.ImageId != database.ImageId) return x;
            isAdded = true;
            return x with { Databases = [.. x.Databases, database] };
        }));
        return isAdded;
    }

    public Task RemoveDatabasesAsync(IReadOnlyCollection<string> folders)
    {
        return ChangeAsync(images => images.Select(
            x => x with { Databases = x.Databases.Where(y => !folders.Contains(y.Folder)).ToList() }));
    }

    public Task RemoveAsync(IReadOnlyCollection<string> names)
    {
        return ChangeAsync(images => images.Where(x => !names.Contains(x.Image)));
    }

    /// <summary>One image as a file of its own, which goes with an exported image.</summary>
    internal static string Write(IEnumerable<SavedImage> images)
    {
        return Header + Serializer.Serialize(new Document
        {
            SchemaVersion = SchemaVersion,
            Images = images
                .OrderBy(x => x.Repository, StringComparer.Ordinal)
                .ThenBy(x => x.Commit, StringComparer.Ordinal)
                .ThenBy(x => x.SavedAtUtc, StringComparer.Ordinal)
                .ToList()
        });
    }

    internal static IReadOnlyList<SavedImage> Read(string yaml)
    {
        Document? document;
        try
        {
            document = Deserializer.Deserialize<Document>(yaml);
        }
        catch (YamlException ex)
        {
            throw new InvalidDataException($"The list of saved images can't be read: {ex.Message}", ex);
        }

        // An empty file is an empty list. Any other version would be read wrongly, and then written over.
        if (document == null) return [];
        if (document.SchemaVersion != SchemaVersion)
            throw new InvalidDataException(
                $"The list of saved images has version {document.SchemaVersion}, and this TestMap reads version {SchemaVersion}.");
        return (document.Images ?? []).Select(Complete).ToList();
    }

    /// <summary>An entry without these says nothing about an image. The rest can be empty.</summary>
    private static SavedImage Complete(SavedImage? image, int index)
    {
        var missing = image switch
        {
            null => "anything in it",
            _ when string.IsNullOrWhiteSpace(image.Image) => "an image",
            _ when string.IsNullOrWhiteSpace(image.ImageId) => "an image_id",
            _ when string.IsNullOrWhiteSpace(image.Repository) => "a repository",
            _ when string.IsNullOrWhiteSpace(image.Commit) => "a commit",
            _ => null
        };
        if (missing != null)
            throw new InvalidDataException(
                $"The list of saved images can't be used: entry {index + 1} is without {missing}. Take it out, and the " +
                "next run checks that image again.");
        if (image!.Databases?.Any(x => x is not { HasSafeFolder: true }) == true)
            throw new InvalidDataException(
                $"The list of saved images can't be used: a database of entry {index + 1} has no folder, or one that " +
                "TestMap didn't make. Take it out.");
        return image with
        {
            Sdks = image.Sdks ?? [],
            RuntimesOf = image.RuntimesOf ?? [],
            SavedAtUtc = image.SavedAtUtc ?? string.Empty,
            TestMethodsSha256 = image.TestMethodsSha256 ?? string.Empty,
            Flaky = (image.Flaky ?? []).OfType<string>().ToList(),
            Rules = image.Rules ?? string.Empty,
            Databases = (image.Databases ?? []).Select(x => x with
            {
                ImageId = x.ImageId ?? string.Empty,
                Sha256 = x.Sha256 ?? string.Empty,
                SavedAtUtc = x.SavedAtUtc ?? string.Empty,
                CollectedWith = x.CollectedWith ?? string.Empty
            }).ToList()
        };
    }

    /// <summary>Several repositories, and several runs of TestMap, can write at the same time.</summary>
    private async Task ChangeAsync(Func<IReadOnlyList<SavedImage>, IEnumerable<SavedImage>> change)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        await using var held = await LockAsync();
        var changed = Write(change(await ReadAsync()));
        // On Windows, a file that someone is reading can't be replaced at that moment.
        await RetryAsync(ShortWait, async () =>
        {
            await new AtomicFilePublisher().PublishAsync(Path, Encoding.UTF8.GetBytes(changed));
            return true;
        });
    }

    private Task<FileStream> LockAsync()
    {
        // The system lets go of it when the process ends, however it ends. The file stays: were it deleted, two could
        // hold a file of this name at once.
        return RetryAsync(LongestWait, () => Task.FromResult(
            new FileStream(Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)));
    }

    private static async Task<T> RetryAsync<T>(TimeSpan longest, Func<Task<T>> attempt)
    {
        var deadline = DateTimeOffset.UtcNow + longest;
        while (true)
        {
            try
            {
                return await attempt();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
        }
    }

    /// <summary>
    /// The arguments in the name of a test can be anything. Without quotes, YAML turns some line breaks and tabs into
    /// others, and the name wouldn't be the same when it is read.
    /// </summary>
    private sealed class ExactText(IEventEmitter next) : ChainedEventEmitter(next)
    {
        public override void Emit(ScalarEventInfo eventInfo, IEmitter emitter)
        {
            if (eventInfo.Source.Value is string text && text.Any(x => char.IsControl(x) || x is '\u2028' or '\u2029' or '\ufeff'))
                eventInfo.Style = ScalarStyle.DoubleQuoted;
            base.Emit(eventInfo, emitter);
        }
    }

    private sealed class Document
    {
        public int SchemaVersion { get; set; }
        public List<SavedImage>? Images { get; set; }
    }
}
