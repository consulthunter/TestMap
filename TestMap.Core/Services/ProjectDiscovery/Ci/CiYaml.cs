using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace TestMap.Services.ProjectDiscovery.Ci;

/// <summary>Loads a workflow or action file as plain nodes. Nothing in it is turned into an object or run.</summary>
internal static class CiYaml
{
    /// <summary>Deeper files are refused, because the loader calls itself for each level.</summary>
    private const int DeepestLevel = 50;

    public static YamlMappingNode? Load(string text)
    {
        try
        {
            var parser = new Parser(new StringReader(text));
            var depth = 0;
            while (parser.MoveNext())
            {
                depth += parser.Current!.NestingIncrease;
                // An alias can hold itself, or make a small file huge. Workflows hardly use them.
                if (depth > DeepestLevel || parser.Current is AnchorAlias) return null;
            }

            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            return stream.Documents.Count == 1 ? stream.Documents[0].RootNode as YamlMappingNode : null;
        }
        catch (Exception exception) when (exception is YamlException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static YamlNode? Get(this YamlNode? node, string key)
    {
        return node is YamlMappingNode mapping
            ? mapping.Children.FirstOrDefault(x => x.Key is YamlScalarNode name && name.Value == key).Value
            : null;
    }

    public static string Text(this YamlNode? node)
    {
        return (node as YamlScalarNode)?.Value ?? string.Empty;
    }

    public static IEnumerable<KeyValuePair<string, YamlNode>> Entries(this YamlNode? node)
    {
        return node is YamlMappingNode mapping
            ? mapping.Children.Where(x => x.Key is YamlScalarNode).Select(x => KeyValuePair.Create(x.Key.Text(), x.Value))
            : [];
    }

    public static IEnumerable<YamlNode> Items(this YamlNode? node)
    {
        return node is YamlSequenceNode sequence ? sequence.Children : [];
    }

    public static int Line(this YamlNode node)
    {
        return (int)node.Start.Line;
    }

    /// <summary>The line of the file that a line of a script stands on. Only a <c>|</c> block keeps its lines.</summary>
    public static int LineOf(this YamlScalarNode node, int lineInText)
    {
        return node.Style == ScalarStyle.Literal ? node.Line() + 1 + lineInText : node.Line();
    }
}
