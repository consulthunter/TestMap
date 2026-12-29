using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class CollectionRulesTests
{
    private static readonly EnvironmentAnswer[] Answers =
        [new("sdk", "8.0.428", "", "", null, ""), new("test-filter", "none", "", "", null, "")];

    private static readonly string Key = CollectionRules.Key("sha256:a", "stryker 1", 4, "build");

    [Fact]
    [Trait("Category", "Unit")]
    public void Reuse_WhenEverythingIsTheSame_IsYes()
    {
        var (canReuse, reason) = CollectionRules.Reuse(Earlier(Key), Answers, Key);

        Assert.True(canReuse);
        Assert.Contains("baseline_1", reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("sha256:b", "stryker 1", 4, "build")]
    [InlineData("sha256:a", "stryker 2", 4, "build")]
    [InlineData("sha256:a", "stryker 1", 5, "build")]
    [InlineData("sha256:a", "stryker 1", 4, "other")]
    public void Reuse_WithAnotherImageToolSettingOrBuild_IsNo(string image, string tools, int concurrency, string build)
    {
        Assert.False(
            CollectionRules.Reuse(Earlier(Key), Answers, CollectionRules.Key(image, tools, concurrency, build)).CanReuse);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Reuse_WithOtherRules_IsNo()
    {
        Assert.Contains(RuleVersions.All, Key);
        Assert.False(CollectionRules.Reuse(Earlier(Key.Replace(RuleVersions.All, "environment-1")), Answers, Key).CanReuse);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("sdk", "9.0.100")]
    [InlineData("test-filter", "Category!=Slow")]
    [InlineData("a-new-question", "x")]
    public void Reuse_WithAnotherAnswer_IsNoAndNamesTheQuestion(string question, string value)
    {
        EnvironmentAnswer[] answers =
            [.. Answers.Where(x => x.Question != question), new(question, value, "", "", null, "")];

        var (canReuse, reason) = CollectionRules.Reuse(Earlier(Key), answers, Key);

        Assert.False(canReuse);
        Assert.Contains(question, reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Reuse_WithoutCompleteResults_IsNo()
    {
        Assert.False(CollectionRules.Reuse(null, Answers, Key).CanReuse);
        Assert.Equal((false, "It failed."), CollectionRules.Reuse(Earlier(Key) with { Problem = "It failed." }, Answers, Key));
    }

    /// <summary>An update of TestMap that changes no rule doesn't end an experiment.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void MeasuredWith_IsTheKeyWithoutTheBuild()
    {
        Assert.Equal(CollectionRules.MeasuredWith("sha256:a", "stryker 1", 4) + "; testmap=build", Key);
    }

    private static CollectedResults Earlier(string key)
    {
        return new CollectedResults("baseline_1", key, Answers.ToDictionary(x => x.Question, x => x.Value), string.Empty);
    }
}
