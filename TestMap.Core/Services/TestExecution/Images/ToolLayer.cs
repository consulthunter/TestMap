namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// A small image on top of a repository's image, with the tools for one kind of measurement. The repository's own image has
/// none of them, so another version of a tool replaces only its layer.
/// </summary>
/// <param name="Name">The end of its name, after the name of the repository's image.</param>
/// <param name="Tools">
/// The packages in it, as the label of the shared image lists them, each with the program that it adds.
/// </param>
internal sealed record ToolLayer(string Name, IReadOnlyList<(string Package, string Program)> Tools)
{
    /// <summary>Merges coverage files. What collects the coverage comes with the packages of a repository.</summary>
    public static readonly ToolLayer Coverage = new(
        "coverage",
        [("dotnet-coverage", "dotnet-coverage"), ("dotnet-reportgenerator-globaltool", "reportgenerator")]);

    public static readonly ToolLayer Mutation = new("mutation", [("dotnet-stryker", "dotnet-stryker")]);

    public static readonly IReadOnlyList<ToolLayer> All = [Coverage, Mutation];

    /// <summary>Where <c>dotnet tool install -g</c> puts them in the shared image.</summary>
    private const string Folder = "/root/.dotnet/tools";

    /// <summary>Only its own part of the shared image's label. Another version of any other tool changes nothing here.</summary>
    public string VersionsIn(string label)
    {
        return string.Join(", ", label
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(x => Tools.Any(tool => x.StartsWith(tool.Package + " ", StringComparison.Ordinal))));
    }

    /// <param name="image">The repository's image. By its name, since a Dockerfile takes no id.</param>
    public string Dockerfile(string image, string toolsImage)
    {
        var lines = new List<string> { "# Written by TestMap.", $"FROM {image}" };
        foreach (var (package, program) in Tools)
        {
            lines.Add($"COPY --from={toolsImage} {Folder}/{program} {Folder}/{program}");
            lines.Add($"COPY --from={toolsImage} {Folder}/.store/{package} {Folder}/.store/{package}");
        }

        lines.Add($"ENV PATH=\"${{PATH}}:{Folder}\"");
        return string.Join('\n', lines) + "\n";
    }
}
