using System.Globalization;
using System.Text.RegularExpressions;
using TestMap.Experiments.Rules;
using TestMap.Models.Experiment;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.UnitTests.Rules;

public sealed class RulesPageTests
{
    /// <summary>
    /// Docs/reference/rules.md is written from the rules in the code. Run the tests with TESTMAP_UPDATE_DOCS=1 to write it
    /// again after changing a rule.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Page_IsTheOneTheRulesGive()
    {
        var path = Path.Combine(RepositoryRoot.Path, RulesPage.FilePath);
        var page = RulesPage.Write();
        if (Environment.GetEnvironmentVariable("TESTMAP_UPDATE_DOCS") == "1") File.WriteAllText(path, page);

        var saved = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : string.Empty;
        Assert.True(saved == page,
            "Docs/reference/rules.md is out of date. Run the unit tests with TESTMAP_UPDATE_DOCS=1 to write it again.");
    }

    /// <summary>What XNoseNext looks at stands on the page about measurements too, and in the prompts.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Smells_ArePartOfThePageAboutMeasurements()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryRoot.Path, "Docs", "components", "measurements.md"));

        Assert.All(TestSmellKinds.OfATest, x => Assert.Contains($"| `{x.Key}` | {x.Value} |", page));
        Assert.Contains($"`{TestSmellKinds.OfAClass}`", page);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Catalog_EveryRuleIsComplete()
    {
        Assert.Equal(41, RuleCatalog.All.Count);
        Assert.Equal(RuleCatalog.All.Count, RuleCatalog.All.Select(x => x.Rule.Id).Distinct().Count());
        Assert.All(RuleCatalog.All.GroupBy(x => x.Rule.Group), group =>
            Assert.Equal(Enumerable.Range(1, group.Count()), group.Select(x => x.Rule.Order)));
        Assert.All(RuleCatalog.All, entry =>
        {
            Assert.EndsWith("?", entry.Rule.Question);
            Assert.NotEmpty(entry.Rule.Steps);
            Assert.NotEmpty(entry.Rule.Recorded);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Page_EveryLinkWithinItHasATarget()
    {
        var page = RulesPage.Write();
        var headings = Regex.Matches(page, "^#+ (.+)$", RegexOptions.Multiline)
            .Select(x => x.Groups[1].Value.ToLowerInvariant().Replace(' ', '-'))
            .ToHashSet();

        Assert.All(Regex.Matches(page, @"\]\(#([^)]+)\)"), link => Assert.Contains(link.Groups[1].Value, headings));
        Assert.All(Regex.Matches(page, @"\]\((\.\.?/[^)#]+)\)"), link => Assert.True(
            File.Exists(Path.Combine(RepositoryRoot.Path, "Docs", "reference", link.Groups[1].Value)),
            link.Groups[1].Value));
    }

    /// <summary>The text of the impact rule names the two limits, so they can't change alone.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Impact_NamesTheLimitsInTheCode()
    {
        var steps = string.Join("\n", RuleCatalog.All.Single(x => x.Rule.Id == "impact").Rule.Steps);

        Assert.Contains(
            $"by at least {EvaluationImpactPolicy.CoverageNoiseFloor.ToString(CultureInfo.InvariantCulture)},", steps);
        Assert.Contains(
            $"by at least {EvaluationImpactPolicy.MutationNoiseFloor.ToString(CultureInfo.InvariantCulture)} percentage point",
            steps);
    }
}
