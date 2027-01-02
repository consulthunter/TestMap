using System.Xml;
using System.Xml.Linq;

namespace TestMap.Services.ProjectDiscovery;

/// <summary>
/// The properties and packages written in one project file. Only the file itself is read: what a
/// Directory.Build.props or a condition adds isn't seen.
/// </summary>
internal sealed record ProjectFileAnalysis(
    IReadOnlyDictionary<string, ProjectFileValue> Properties,
    IReadOnlyList<ProjectFileValue> PackageReferences)
{
    /// <summary>A file that couldn't be read. Every rule then falls back to its default.</summary>
    public static ProjectFileAnalysis Empty { get; } =
        new(new Dictionary<string, ProjectFileValue>(), []);

    public static ProjectFileAnalysis Read(string projectFilePath)
    {
        try
        {
            var doc = XDocument.Load(projectFilePath, LoadOptions.SetLineInfo);
            var properties = doc.Descendants()
                .Where(x => x.Parent?.Name.LocalName == "PropertyGroup")
                .Where(x => !x.HasElements)
                .GroupBy(x => x.Name.LocalName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    x => x.Key,
                    x => ValueOf(x.Key, x.ToList()),
                    StringComparer.OrdinalIgnoreCase);
            var packageReferences = doc.Descendants()
                .Where(x => x.Name.LocalName == "PackageReference")
                .Select(x => new ProjectFileValue(
                    (x.Attribute("Include")?.Value ?? x.Attribute("Update")?.Value ?? string.Empty).Trim(),
                    LineOf(x)))
                .Where(x => x.Value.Length > 0)
                .DistinctBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new ProjectFileAnalysis(properties, packageReferences);
        }
        catch
        {
            return Empty;
        }
    }

    /// <summary>The value of a property, or an empty text when the file doesn't set it.</summary>
    public string GetProperty(string name)
    {
        return Properties.TryGetValue(name, out var property) ? property.Value : string.Empty;
    }

    public int? GetPropertyLine(string name)
    {
        return Properties.TryGetValue(name, out var property) ? property.Line : null;
    }

    /// <summary>
    /// The last one, as MSBuild does it. Of several lists of target frameworks the last without a condition, since the others
    /// are often only for Windows.
    /// </summary>
    private static ProjectFileValue ValueOf(string name, IReadOnlyList<XElement> elements)
    {
        var element = name.StartsWith("TargetFramework", StringComparison.OrdinalIgnoreCase)
            ? elements.LastOrDefault(x => !HasCondition(x)) ?? elements[^1]
            : elements[^1];
        return new ProjectFileValue(element.Value.Trim(), LineOf(element));
    }

    private static bool HasCondition(XElement property)
    {
        return property.Attribute("Condition") != null || property.Parent?.Attribute("Condition") != null;
    }

    private static int? LineOf(XElement element)
    {
        return ((IXmlLineInfo)element).HasLineInfo() ? ((IXmlLineInfo)element).LineNumber : null;
    }
}

internal sealed record ProjectFileValue(string Value, int? Line);
