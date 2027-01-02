using YamlDotNet.RepresentationModel;

namespace TestMap.Services.ProjectDiscovery.Ci;

/// <summary>Every combination of a job's matrix, as GitHub makes them.</summary>
internal static class CiMatrix
{
    /// <summary>GitHub allows no more than this for one job.</summary>
    private const int MostCombinations = 256;

    /// <returns>One empty combination for a job without a matrix, or with one that can't be read.</returns>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Expand(YamlNode? matrix, CiScope scope)
    {
        var combinations = new List<Dictionary<string, string>> { new() };
        var axes = new HashSet<string>();
        foreach (var (name, values) in matrix.Entries().Where(x => x.Key is not ("include" or "exclude")))
        {
            axes.Add(name);
            // A list that an earlier job makes, for example with fromJSON, stays unknown.
            var options = values is YamlSequenceNode
                ? values.Items().Select(x => ValuesOf(name, x, scope)).ToList()
                : [new Dictionary<string, string> { [name] = CiText.Unknown.ToString() }];
            if (options.Count == 0 || combinations.Count * options.Count > MostCombinations) return [new Dictionary<string, string>()];
            combinations = combinations
                .SelectMany(combination => options.Select(option => Join(combination, option)))
                .ToList();
        }

        foreach (var excluded in EntriesOf(matrix.Get("exclude"), scope))
            combinations.RemoveAll(x => excluded.All(y => x.GetValueOrDefault(y.Key) == y.Value));

        return Include(combinations, axes, EntriesOf(matrix.Get("include"), scope));
    }

    /// <summary>
    /// An entry of <c>include</c> is added to each combination whose own values it doesn't change. If there is
    /// none, it becomes a combination.
    /// </summary>
    private static List<Dictionary<string, string>> Include(
        List<Dictionary<string, string>> combinations,
        HashSet<string> axes,
        List<Dictionary<string, string>> included)
    {
        if (axes.Count == 0 && included.Count > 0) return included.Take(MostCombinations).ToList();

        var added = new List<Dictionary<string, string>>();
        foreach (var entry in included)
        {
            var own = entry.Where(x => axes.Contains(x.Key.Split('.')[0])).ToList();
            var fitting = combinations.Where(x => own.All(y => x.GetValueOrDefault(y.Key) == y.Value)).ToList();
            foreach (var combination in fitting)
            foreach (var (name, value) in entry)
                combination[name] = value;
            if (fitting.Count == 0) added.Add(entry);
        }

        return combinations.Concat(added).Take(MostCombinations).ToList();
    }

    private static List<Dictionary<string, string>> EntriesOf(YamlNode? list, CiScope scope)
    {
        return list.Items()
            .Select(entry => entry.Entries()
                .Select(x => ValuesOf(x.Key, x.Value, scope))
                .Aggregate(new Dictionary<string, string>(), Join))
            .Where(x => x.Count > 0)
            .ToList();
    }

    /// <summary>A value, or for an entry with fields each of them as <c>name.field</c>.</summary>
    private static Dictionary<string, string> ValuesOf(string name, YamlNode value, CiScope scope)
    {
        return value is YamlMappingNode
            ? value.Entries().ToDictionary(x => $"{name}.{x.Key}", x => ValueOf(x.Value, scope))
            : new Dictionary<string, string> { [name] = ValueOf(value, scope) };
    }

    private static string ValueOf(YamlNode value, CiScope scope)
    {
        return value is YamlScalarNode ? scope.Resolve(value.Text()) : CiText.Unknown.ToString();
    }

    private static Dictionary<string, string> Join(Dictionary<string, string> first, Dictionary<string, string> second)
    {
        var joined = new Dictionary<string, string>(first);
        foreach (var (name, value) in second) joined[name] = value;
        return joined;
    }
}
