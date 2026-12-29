using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>
/// An archive as <c>docker image save</c> writes it: an index with the name, behind it an index with the image and what
/// BuildKit says about its build, and the parts of both. A test can spoil any of it.
/// </summary>
internal sealed class SavedArchive
{
    public SavedArchive(string name, params string[] labels)
    {
        var layer = AddBlob("a layer");
        var config = AddBlob(new JsonObject
        {
            ["config"] = new JsonObject
            {
                ["Labels"] = new JsonObject(labels.Select(x =>
                    KeyValuePair.Create<string, JsonNode?>(x.Split('=')[0], x.Split('=')[1])))
            }
        }.ToJsonString());
        ConfigId = (string)config["digest"]!;
        var image = AddBlob(Manifest(config, layer));
        var attestation = AddBlob(Manifest(AddBlob("{}"), AddBlob("{\"_type\":\"statement\"}")));
        attestation["annotations"] = new JsonObject { ["vnd.docker.reference.type"] = "attestation-manifest" };
        // Docker names the other systems of an image too, without having them.
        var elsewhere = Describe(Encoding.UTF8.GetBytes("for another system"));

        Inner = new JsonObject { ["manifests"] = new JsonArray(image, attestation, elsewhere) };
        Index = new JsonObject { ["schemaVersion"] = 2, ["manifests"] = new JsonArray(new JsonObject()) };
        Tags = new JsonArray(new JsonObject
        {
            ["Config"] = PathOf(ConfigId), ["RepoTags"] = new JsonArray(name), ["Layers"] = new JsonArray(PathOf((string)layer["digest"]!))
        });
        Name = name;
    }

    public string Name { get; }
    public string ConfigId { get; }
    public JsonObject Inner { get; }

    /// <summary>What index.json holds. The descriptor of the image goes into it when the file is written.</summary>
    public JsonObject Index { get; }

    public JsonArray Tags { get; }

    /// <summary>What comes after everything else, with any name and of any type.</summary>
    public List<TarEntry> Extra { get; } = [];

    /// <summary>The parts, by their path.</summary>
    public Dictionary<string, byte[]> Blobs { get; } = [];

    /// <summary>Another descriptor of the same image, with one annotation.</summary>
    public JsonObject Named(string annotation, string name)
    {
        var descriptor = Describe(Encoding.UTF8.GetBytes(Inner.ToJsonString()));
        descriptor["mediaType"] = "application/vnd.oci.image.index.v1+json";
        descriptor["annotations"] = new JsonObject { [annotation] = name };
        return descriptor;
    }

    /// <returns>The id of the image.</returns>
    public string Write(string path)
    {
        var top = Named("io.containerd.image.name", $"docker.io/{Name}");
        top["annotations"]!["org.opencontainers.image.ref.name"] = Name[(Name.LastIndexOf(':') + 1)..];
        Index["manifests"]!.AsArray()[0] = top;
        AddBlob(Inner.ToJsonString());

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        using var archive = new TarWriter(file);
        archive.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "blobs/"));
        archive.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "blobs/sha256/"));
        foreach (var (name, data) in Blobs) archive.WriteEntry(FileEntry(name, data));
        archive.WriteEntry(FileEntry("index.json", Encoding.UTF8.GetBytes(Index.ToJsonString())));
        archive.WriteEntry(FileEntry("manifest.json", Encoding.UTF8.GetBytes(Tags.ToJsonString())));
        archive.WriteEntry(FileEntry("oci-layout", "{\"imageLayoutVersion\":\"1.0.0\"}"u8.ToArray()));
        foreach (var entry in Extra) archive.WriteEntry(entry);
        return (string)top["digest"]!;
    }

    public static TarEntry FileEntry(string name, byte[] data)
    {
        return new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) };
    }

    /// <summary>Every name that Docker or containerd would find in the file, with the id behind it.</summary>
    public static Dictionary<string, string> NamesIn(string path)
    {
        var names = new Dictionary<string, string>();
        using var file = File.OpenRead(path);
        using var reader = new TarReader(file);
        while (reader.GetNextEntry() is { } entry)
        {
            // Docker resolves the path first.
            var name = Path.GetRelativePath("/", Path.GetFullPath("/" + entry.Name)).Replace('\\', '/');
            if (name is not ("index.json" or "manifest.json")) continue;
            var json = JsonNode.Parse(entry.DataStream!)!;
            if (name == "manifest.json")
            {
                foreach (var tag in json.AsArray().SelectMany(x => x!["RepoTags"]!.AsArray())) names.TryAdd((string)tag!, "by tag");
                continue;
            }

            foreach (var image in json["manifests"]!.AsArray())
            {
                var full = image!["annotations"]?["io.containerd.image.name"] ?? image["annotations"]?["org.opencontainers.image.ref.name"];
                if (full != null) names[((string)full!).Replace("docker.io/", "")] = (string)image["digest"]!;
            }
        }

        return names;
    }

    public JsonObject AddBlob(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var descriptor = Describe(data);
        Blobs[PathOf((string)descriptor["digest"]!)] = data;
        return descriptor;
    }

    private static string Manifest(JsonObject config, JsonObject layer)
    {
        return new JsonObject { ["config"] = config.DeepClone(), ["layers"] = new JsonArray(layer.DeepClone()) }.ToJsonString();
    }

    private static JsonObject Describe(byte[] data)
    {
        return new JsonObject
        {
            ["mediaType"] = "application/vnd.oci.image.manifest.v1+json",
            ["digest"] = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(data)),
            ["size"] = data.Length
        };
    }

    private static string PathOf(string digest)
    {
        return $"blobs/sha256/{digest["sha256:".Length..]}";
    }
}
