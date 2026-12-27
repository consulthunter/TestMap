using System.Reflection;

namespace TestMap.Rules;

/// <summary>Every rule, found by its <see cref="RuleAttribute"/> and in the order of the page.</summary>
public static class RuleCatalog
{
    private const BindingFlags EveryMethod =
        BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.DeclaredOnly;

    public static IReadOnlyList<RuleEntry> All { get; } = typeof(RuleCatalog).Assembly.GetTypes()
        .SelectMany(type => type.GetMethods(EveryMethod))
        .Select(method => (Method: method, Rule: method.GetCustomAttribute<RuleAttribute>()))
        .Where(x => x.Rule != null)
        .Select(x => new RuleEntry(x.Rule!, $"{x.Method.DeclaringType!.Name}.{x.Method.Name}"))
        .OrderBy(x => x.Rule.Group)
        .ThenBy(x => x.Rule.Order)
        .ToList();
}

/// <param name="Function">The type and function that decides, for the page.</param>
public sealed record RuleEntry(RuleAttribute Rule, string Function);
