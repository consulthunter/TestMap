using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Rules;

namespace TestMap.UnitTests.Projects;

/// <summary>Which project may know which.</summary>
public class ProjectBordersTests
{
    private static readonly Assembly Core = typeof(RuleAttribute).Assembly;
    private static readonly Assembly Generator = typeof(PatchTask).Assembly;
    private static readonly Assembly Experiments = typeof(ITaskDefinition).Assembly;

    [Fact]
    public void TheGenerator_KnowsNeitherTheExperimentsNorADatabase()
    {
        var used = UsedAssemblies(Generator);

        Assert.Contains("TestMap.Core", used);
        Assert.DoesNotContain("TestMap", used);
        Assert.DoesNotContain("TestMap.Experiments", used);
        Assert.DoesNotContain(used, x => x.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.DoesNotContain("Microsoft.Data.Sqlite", used);
    }

    /// <summary>The database is in the project that the generator stands on, so the compiler doesn't keep it out.</summary>
    [Fact]
    public void TheGenerator_UsesNothingThatSaves()
    {
        var used = UsedNamespaces(Generator);

        Assert.Contains("TestMap.Services.TestExecution.Images", used);
        Assert.DoesNotContain(used, x => x.StartsWith("TestMap.Persistence", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatBothStandOn_KnowsNeither()
    {
        var used = UsedAssemblies(Core);

        Assert.DoesNotContain(used, x => x.StartsWith("TestMap", StringComparison.Ordinal));
    }

    /// <summary>A rule in a project that the rules page doesn't read would be missing from it without a word.</summary>
    [Fact]
    public void EveryRule_IsOnThePage()
    {
        const BindingFlags every = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var rules = new[] { Core, Generator, Experiments, typeof(Program).Assembly }
            .SelectMany(x => x.GetTypes())
            .SelectMany(x => x.GetMethods(every))
            .Count(x => x.GetCustomAttribute<RuleAttribute>() != null);

        Assert.Equal(rules, RuleCatalog.All.Count);
    }

    private static List<string> UsedAssemblies(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(x => x.Name!).ToList();

    private static HashSet<string> UsedNamespaces(Assembly assembly)
    {
        using var file = new PEReader(File.OpenRead(assembly.Location));
        var reader = file.GetMetadataReader();
        return reader.TypeReferences
            .Select(x => reader.GetString(reader.GetTypeReference(x).Namespace))
            .ToHashSet(StringComparer.Ordinal);
    }
}
