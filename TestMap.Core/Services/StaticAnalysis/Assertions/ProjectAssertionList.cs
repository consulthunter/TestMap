using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TestMap.Models.Configuration.Testing;
using TestMap.Models.Testing;

namespace TestMap.Services.StaticAnalysis.Assertions;

/// <summary>
/// A repository's own assertions and their kinds, from <see cref="TestingConfig.ProjectAssertions"/>. An
/// entry is a method name, "BeSuccess", or a name with its arguments, "BeSuccess()" or "BeSuccess(value)".
/// One with arguments matches only calls with as many, and wins over one without.
/// </summary>
public sealed partial class ProjectAssertionList
{
    private readonly Dictionary<(string Name, int? Arguments), AssertionKind> _kinds;

    private ProjectAssertionList(Dictionary<(string, int?), AssertionKind> kinds)
    {
        _kinds = kinds;
    }

    public static ProjectAssertionList Empty { get; } = new([]);

    /// <summary>The same for the same entries, in whatever order the config has them. <c>none</c> without any.</summary>
    public string Checksum
    {
        get
        {
            if (_kinds.Count == 0) return "none";
            var entries = _kinds.Select(x => $"{x.Key.Name}/{x.Key.Arguments}={x.Value}").Order(StringComparer.Ordinal);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', entries))))[..12];
        }
    }

    /// <exception cref="InvalidOperationException">An entry isn't a method, or a repository isn't owner/name.</exception>
    public static ProjectAssertionList ForRepository(TestingConfig config, string owner, string name)
    {
        var entries = config.ProjectAssertions
            .Where(entry => entry.Key.Equals($"{owner}/{name}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(entry => entry.Value);

        var kinds = new Dictionary<(string, int?), AssertionKind>();
        foreach (var (method, kind) in entries) kinds[Parse(method)] = kind;
        return kinds.Count == 0 ? Empty : new ProjectAssertionList(kinds);
    }

    /// <summary>Checks every entry, so that a mistake stops a run before it starts.</summary>
    /// <exception cref="InvalidOperationException">An entry isn't a method, or a repository isn't owner/name.</exception>
    public static void Validate(TestingConfig config)
    {
        foreach (var (repository, methods) in config.ProjectAssertions)
        {
            if (!RepositoryName().IsMatch(repository))
                throw new InvalidOperationException(
                    $"TestingConfig.ProjectAssertions names '{repository}', which isn't a repository like 'owner/name'.");
            foreach (var method in methods.Keys) Parse(method);
        }
    }

    public AssertionKind? Find(string methodName, int argumentCount)
    {
        if (_kinds.TryGetValue((methodName, argumentCount), out var exact)) return exact;
        return _kinds.TryGetValue((methodName, null), out var any) ? any : null;
    }

    private static (string Name, int? Arguments) Parse(string method)
    {
        var match = MethodEntry().Match(method);
        if (!match.Success)
            throw new InvalidOperationException(
                $"TestingConfig.ProjectAssertions has the entry '{method}'. Write a method's name, such as " +
                "'BeSuccess', or its name and arguments, such as 'BeSuccess()' or 'BeSuccess(value)'.");

        int? arguments = !match.Groups["arguments"].Success
            ? null
            : string.IsNullOrWhiteSpace(match.Groups["arguments"].Value)
                ? 0
                : match.Groups["arguments"].Value.Split(',').Length;
        return (match.Groups["name"].Value, arguments);
    }

    [GeneratedRegex(@"^\s*(?<name>[\p{L}_][\p{L}\p{N}_]*)\s*(\((?<arguments>[^()]*)\))?\s*$")]
    private static partial Regex MethodEntry();

    [GeneratedRegex(@"^[^/\s]+/[^/\s]+$")]
    private static partial Regex RepositoryName();
}
