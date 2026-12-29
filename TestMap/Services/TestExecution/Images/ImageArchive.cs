using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// Reads an archive of <c>docker image save</c> that comes from somewhere else, and writes a clean one from its checked
/// parts.
///
/// <c>docker load</c> takes every name it finds, also one that replaces an image of this machine, and it finds them in
/// more than one place. So nothing that Docker reads names from is passed on: TestMap writes those files itself, with
/// the one expected name. Everything else is data that has to match its own checksum and belong to that image.
/// </summary>
internal static partial class ImageArchive
{
    private const string BlobFolder = "blobs/sha256";
    private const string ContainerdName = "io.containerd.image.name";
    private const string OciName = "org.opencontainers.image.ref.name";
    private const string Hub = "docker.io/";
    private const int MostEntries = 1000;
    private const int LargestJson = 1024 * 1024;

    private static readonly string[] MediaTypes =
    [
        "application/vnd.oci.image.index.v1+json",
        "application/vnd.oci.image.manifest.v1+json",
        "application/vnd.docker.distribution.manifest.list.v2+json",
        "application/vnd.docker.distribution.manifest.v2+json"
    ];

    /// <param name="source">Has to be able to seek.</param>
    /// <param name="image">The only name that the archive may hold.</param>
    /// <param name="labels">What the image has to be labelled with, each as key=value.</param>
    /// <returns>The ids that Docker can give this image. Which one depends on how a Docker stores images.</returns>
    public static IReadOnlySet<string> CopyChecked(
        Stream source, Stream destination, string image, IEnumerable<string> labels)
    {
        try
        {
            using var writer = new TarWriter(destination, TarEntryFormat.Gnu, true);
            var parts = CopyBlobs(source, writer);
            var content = Check(parts, image, labels);
            Write(writer, "oci-layout", new { imageLayoutVersion = "1.0.0" });
            Write(writer, "index.json", new
            {
                schemaVersion = 2,
                mediaType = MediaTypes[0],
                manifests = new[]
                {
                    new
                    {
                        mediaType = content.MediaType,
                        digest = content.Root,
                        size = parts.Blobs[content.Root].Length,
                        annotations = new Dictionary<string, string>
                        {
                            [ContainerdName] = Hub + image,
                            [OciName] = TagOf(image)
                        }
                    }
                }
            });
            Write(writer, "manifest.json", new[]
            {
                new { Config = PathOf(content.Config), RepoTags = new[] { image }, Layers = content.Layers.Select(PathOf) }
            });
            return new HashSet<string>([content.Root, content.Manifest, content.Config]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
                                       or FormatException or EndOfStreamException)
        {
            throw new InvalidDataException($"The file isn't an image that Docker saved: {ex.Message}", ex);
        }
    }

    private static Parts CopyBlobs(Stream source, TarWriter writer)
    {
        var parts = new Parts();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new TarReader(source, true);
        while (reader.GetNextEntry() is { } entry)
        {
            var isFolder = entry.EntryType == TarEntryType.Directory;
            var name = isFolder && entry.Name.EndsWith('/') ? entry.Name[..^1] : entry.Name;
            if (!seen.Add(name)) throw Refuse("it holds an entry twice");
            if (seen.Count > MostEntries) throw Refuse("it holds too many entries");
            if (isFolder && name is "blobs" or BlobFolder) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw Refuse("it holds something other than files, such as a link");

            // Only the names that Docker writes, letter by letter. It would also read "x/../index.json" as index.json.
            if (name is "index.json" or "manifest.json" or "repositories" or "oci-layout")
            {
                if (entry.Length > LargestJson) throw Refuse($"{name} is too large");
                parts.Files[name] = Parse(ReadAll(entry));
            }
            else if (BlobPath().Match(name) is { Success: true } blob)
            {
                CopyBlob(entry, "sha256:" + blob.Groups[1].Value, writer, parts);
            }
            else
            {
                throw Refuse("it holds a file that doesn't belong to a saved image");
            }
        }

        return parts;
    }

    private static void CopyBlob(TarEntry entry, string digest, TarWriter writer, Parts parts)
    {
        var data = entry.DataStream ?? new MemoryStream();
        if ("sha256:" + Convert.ToHexStringLower(SHA256.HashData(data)) != digest)
            throw Refuse("a part of it doesn't match its checksum");
        data.Position = 0;

        JsonElement? json = null;
        if (entry.Length is > 0 and <= LargestJson && data.ReadByte() == '{')
        {
            data.Position = 0;
            // A layer can begin with the same sign. Then it isn't JSON, and nothing asks for it as JSON.
            try
            {
                json = Parse(ReadAll(entry));
            }
            catch (JsonException)
            {
                json = null;
            }
        }

        parts.Blobs[digest] = new Part(entry.Length, json);
        data.Position = 0;
        writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, PathOf(digest)) { DataStream = data });
    }

    private static Content Check(Parts parts, string image, IEnumerable<string> labels)
    {
        if (!parts.Files.TryGetValue("index.json", out var index) || !parts.Files.TryGetValue("manifest.json", out var tags))
            throw Refuse("it has no index.json or no manifest.json. Export it with Docker 25 or newer");

        if (index.GetProperty("manifests").EnumerateArray().ToArray() is not [var top])
            throw Refuse("it doesn't hold exactly one image");
        var names = NamesOf(top);
        if (!names.TryGetValue(ContainerdName, out var full) || (full != Hub + image && full != image) ||
            (names.TryGetValue(OciName, out var tag) && tag != TagOf(image)))
            throw Refuse($"it should hold only {image}");
        if (tags.EnumerateArray().ToArray() is not [var tagged] ||
            !tagged.GetProperty("RepoTags").EnumerateArray().Select(x => x.GetString()).SequenceEqual([image]))
            throw Refuse($"it should hold only {image}");
        if (parts.Files.TryGetValue("repositories", out var repositories) &&
            !repositories.EnumerateObject().SelectMany(x => x.Value.EnumerateObject().Select(y => $"{x.Name}:{y.Name}"))
                .SequenceEqual([image]))
            throw Refuse($"it should hold only {image}");

        var mediaType = top.GetProperty("mediaType").GetString() ?? string.Empty;
        if (!MediaTypes.Contains(mediaType)) throw Refuse("its image has an unknown type");

        var root = DigestOf(top);
        var used = new HashSet<string>([root]);
        var manifest = FindManifest(parts, root, used);
        var config = DigestOf(manifest.Json.GetProperty("config"));
        CheckLabels(parts.Json(config), labels);
        if (used.Count != parts.Blobs.Count) throw Refuse("it holds data that doesn't belong to the image");
        return new Content(
            root, mediaType, manifest.Digest, config,
            manifest.Json.GetProperty("layers").EnumerateArray().Select(DigestOf).ToList());
    }

    /// <summary>The one image behind the root, which is that image itself or an index with it. Notes everything used.</summary>
    private static (string Digest, JsonElement Json) FindManifest(Parts parts, string root, HashSet<string> used)
    {
        var json = parts.Json(root);
        if (!json.TryGetProperty("manifests", out var children))
        {
            UseManifest(parts, json, used);
            return (root, json);
        }

        var images = new List<(string, JsonElement)>();
        foreach (var child in children.EnumerateArray())
        {
            if (NamesOf(child).Count > 0) throw Refuse("an inner part of it has a name of its own");
            var digest = DigestOf(child);
            // An image for another system is named in the index, but Docker doesn't save what it doesn't have.
            if (!parts.Blobs.ContainsKey(digest)) continue;
            var inner = parts.Json(digest);
            if (inner.TryGetProperty("manifests", out _)) throw Refuse("it holds an index in an index");
            used.Add(digest);
            UseManifest(parts, inner, used);
            if (!IsAttestation(child)) images.Add((digest, inner));
        }

        return images is [var only] ? only : throw Refuse("it doesn't hold exactly one image");
    }

    private static void UseManifest(Parts parts, JsonElement manifest, HashSet<string> used)
    {
        foreach (var part in manifest.GetProperty("layers").EnumerateArray().Prepend(manifest.GetProperty("config")))
        {
            var digest = DigestOf(part);
            if (!parts.Blobs.ContainsKey(digest)) throw Refuse("a part of the image is missing");
            used.Add(digest);
        }
    }

    private static void CheckLabels(JsonElement config, IEnumerable<string> labels)
    {
        var found = config.GetProperty("config").TryGetProperty("Labels", out var all) && all.ValueKind == JsonValueKind.Object
            ? all.EnumerateObject().Select(x => $"{x.Name}={x.Value.GetString()}").ToHashSet()
            : [];
        if (!labels.All(found.Contains)) throw Refuse("its image doesn't have the labels of a repository's image");
    }

    /// <summary>What BuildKit adds about how an image was built. It isn't an image.</summary>
    private static bool IsAttestation(JsonElement descriptor)
    {
        return descriptor.TryGetProperty("annotations", out var annotations) &&
               annotations.TryGetProperty("vnd.docker.reference.type", out var type) &&
               type.GetString() == "attestation-manifest";
    }

    private static Dictionary<string, string?> NamesOf(JsonElement descriptor)
    {
        return descriptor.TryGetProperty("annotations", out var annotations) && annotations.ValueKind == JsonValueKind.Object
            ? annotations.EnumerateObject().Where(x => x.Name is ContainerdName or OciName)
                .ToDictionary(x => x.Name, x => x.Value.GetString())
            : [];
    }

    private static string DigestOf(JsonElement descriptor)
    {
        var digest = descriptor.GetProperty("digest").GetString() ?? string.Empty;
        return Digest().IsMatch(digest) ? digest : throw Refuse("a part of it has no checksum");
    }

    private static string PathOf(string digest)
    {
        return $"{BlobFolder}/{digest["sha256:".Length..]}";
    }

    private static string TagOf(string image)
    {
        return image[(image.LastIndexOf(':') + 1)..];
    }

    private static byte[] ReadAll(TarEntry entry)
    {
        using var memory = new MemoryStream();
        entry.DataStream?.CopyTo(memory);
        return memory.ToArray();
    }

    private static JsonElement Parse(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void Write(TarWriter writer, string name, object content)
    {
        writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(content)))
        });
    }

    private static InvalidDataException Refuse(string reason)
    {
        return new InvalidDataException($"The file isn't loaded: {reason}.");
    }

    [GeneratedRegex(@"\Ablobs/sha256/([0-9a-f]{64})\z")]
    private static partial Regex BlobPath();

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z")]
    private static partial Regex Digest();

    /// <param name="Json">What is in it, when it is small and JSON.</param>
    private sealed record Part(long Length, JsonElement? Json);

    private sealed record Content(
        string Root, string MediaType, string Manifest, string Config, IReadOnlyList<string> Layers);

    private sealed class Parts
    {
        public Dictionary<string, JsonElement> Files { get; } = [];
        public Dictionary<string, Part> Blobs { get; } = [];

        public JsonElement Json(string digest)
        {
            return Blobs.TryGetValue(digest, out var part) && part.Json is { } json
                ? json
                : throw Refuse("a part of the image is missing, or isn't what it should be");
        }
    }
}
