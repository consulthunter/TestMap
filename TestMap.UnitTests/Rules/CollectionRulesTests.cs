using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class CollectionRulesTests
{
    private static readonly EnvironmentAnswer[] Answers =
        [new("sdk", "8.0.428", "", "", null, ""), new("test-filter", "none", "", "", null, "")];

    private static readonly CollectionInputs Inputs = new()
    {
        Image = "sha256:a", Tools = "stryker 1, merge 1", StrykerConcurrency = 4, Machine = "4 processors", Commit = "c1", Plan = "p1",
        Assertions = "none", CallDepth = 3, Layout = "1_Layout", Libraries = "Roslyn 5, Metrics 1"
    };

    private static readonly string Key = CollectionRules.Key(Inputs);

    [Fact]
    [Trait("Category", "Unit")]
    public void Reuse_WhenEverythingIsTheSame_IsYes()
    {
        var (canReuse, reason) = CollectionRules.Reuse(Earlier(Key), Answers, Key);

        Assert.True(canReuse);
        Assert.Contains("baseline_1", reason);
    }

    public static TheoryData<string, string> Changes => new()
    {
        { "image", "the image (sha256:a then, x now)" },
        { "tools", "Stryker or a coverage tool (stryker 1 then, stryker 2 now)" },
        { "concurrency", "the setting StrykerConcurrency (4 then, 5 now)" },
        { "machine", "how much of the machine a container gets (4 then, 6 now)" },
        { "commit", "the commit (c1 then, x now)" },
        { "plan", "the steps that run (p1 then, x now)" },
        { "assertions", "the setting ProjectAssertions (none then, x now)" },
        { "call depth", "the setting MaxTestCodeDepth (3 then, 4 now)" },
        { "layout", "the layout of the database (1_Layout then, x now)" },
        { "libraries", "the packages that read the code (Roslyn 5 then, Roslyn 6 now)" }
    };

    [Theory]
    [Trait("Category", "Unit")]
    [MemberData(nameof(Changes))]
    public void Reuse_WhenOneThingIsAnotherOne_IsNoAndSaysWhich(string change, string expected)
    {
        var now = CollectionRules.Key(change switch
        {
            "image" => Inputs with { Image = "x" },
            "tools" => Inputs with { Tools = "stryker 2, merge 1" },
            "concurrency" => Inputs with { StrykerConcurrency = 5 },
            "machine" => Inputs with { Machine = "6 processors" },
            "commit" => Inputs with { Commit = "x" },
            "plan" => Inputs with { Plan = "x" },
            "assertions" => Inputs with { Assertions = "x" },
            "call depth" => Inputs with { CallDepth = 4 },
            "layout" => Inputs with { Layout = "x" },
            _ => Inputs with { Libraries = "Roslyn 6, Metrics 1" }
        });

        var (canReuse, reason) = CollectionRules.Reuse(Earlier(Key), Answers, now);

        Assert.False(canReuse);
        Assert.Equal($"Not the same as when it was collected: {expected}.", reason);
        // Only an experiment that is on its way can live with other packages.
        Assert.Equal(change == "libraries", CollectionRules.Reuse(Earlier(Key), Answers, now, true).CanReuse);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(RuleVersions.Tests)]
    [InlineData(RuleVersions.Environment)]
    [InlineData(RuleVersions.Analysis)]
    public void Reuse_WithOtherRules_IsNo(string version)
    {
        Assert.Contains(RuleVersions.All, Key);

        var (canReuse, reason) = CollectionRules.Reuse(Earlier(Key.Replace(version, "x-0")), Answers, Key);

        Assert.False(canReuse);
        Assert.Contains($"the rules (x-0 then, {version} now)", reason);
        Assert.True(CollectionRules.IsFromAnotherBuild(Key.Replace(version, "x-0"), Inputs.Layout, Inputs.Libraries));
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
        Assert.Contains($"the answer about {question} (", reason);
        Assert.Contains($"{value} now", reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Reuse_WithoutCompleteResults_IsNo()
    {
        Assert.False(CollectionRules.Reuse(null, Answers, Key).CanReuse);
        Assert.Equal((false, "It failed."), CollectionRules.Reuse(Earlier(Key) with { Problem = "It failed." }, Answers, Key));
    }

    /// <summary>Docker can give the same image another id on another machine.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void WithImage_ChangesOnlyTheImage()
    {
        Assert.Equal(CollectionRules.Key(Inputs with { Image = "sha256:b" }), CollectionRules.WithImage(Key, "sha256:b"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void IsFromAnotherBuild_AsksOnlyWhatNoConfigCanChange()
    {
        Assert.False(CollectionRules.IsFromAnotherBuild(
            CollectionRules.Key(Inputs with { StrykerConcurrency = 9, Assertions = "x" }), Inputs.Layout, Inputs.Libraries));
        Assert.True(CollectionRules.IsFromAnotherBuild(Key, "2_Layout", Inputs.Libraries));
        Assert.True(CollectionRules.IsFromAnotherBuild(Key, Inputs.Layout, "Roslyn 6"));
    }

    /// <summary>What the attempts of an experiment have to share is a part of it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void MeasuredWith_IsTheStartOfTheKey()
    {
        Assert.StartsWith(CollectionRules.MeasuredWith("sha256:a", "stryker 1, merge 1", 4, "4 processors") + "; ", Key);
    }

    private static CollectedResults Earlier(string key)
    {
        return new CollectedResults("baseline_1", key, Answers.ToDictionary(x => x.Question, x => x.Value), string.Empty);
    }
}
