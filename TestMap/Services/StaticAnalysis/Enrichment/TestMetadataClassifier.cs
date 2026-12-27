using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Services.StaticAnalysis.Enrichment;

internal static class TestMetadataClassifier
{
    public static readonly string[] AllowedCategories =
    [
        "UnitTest",
        "IntegrationTest",
        "ApiTest",
        "UiTest",
        "Benchmark",
        "PropertyTest",
        "RegressionTest",
        "SmokeTest",
        "ParameterizedTest",
        "EndToEndTest"
    ];

    public static TestMetadataDecision InferDeterministicMetadata(TestMemberContext context)
    {
        var categories = InferDeterministicCategories(context);
        return new TestMetadataDecision(
            categories,
            CreateFallbackIntent(context.Member.Name),
            "Deterministic",
            GetDeterministicConfidence(categories),
            string.Empty);
    }

    public static TestMetadataDecision ApplyLlmResult(
        TestMetadataDecision deterministicDecision,
        LlmMetadataResult llmResult,
        string promptVersion)
    {
        var categories = MergeCategories(deterministicDecision.Categories, llmResult.Categories);
        return new TestMetadataDecision(
            categories,
            string.IsNullOrWhiteSpace(llmResult.Intent)
                ? deterministicDecision.Intent
                : NormalizeIntent(llmResult.Intent),
            deterministicDecision.Categories.Count > 0 ? "Hybrid" : "Llm",
            llmResult.Confidence ?? GetHybridConfidence(categories),
            promptVersion);
    }

    public static List<string> InferDeterministicCategories(TestMemberContext context)
    {
        var attributes = context.Member.Attributes;
        var text = string.Join(
            "\n",
            attributes,
            context.Member.FullString,
            context.TestObject.FullString,
            context.TestFile.FilePath,
            context.TestProject.FilePath,
            context.TestObject.TestFramework);
        var categories = new HashSet<string>(StringComparer.Ordinal);

        if (HasAttribute("Benchmark") || Mentions("BenchmarkRunner")) categories.Add("Benchmark");

        if (HasAttribute("Theory", "TestCase", "DataRow", "DataTestMethod")) categories.Add("ParameterizedTest");

        if (Mentions("WebApplicationFactory", "TestServer", "HttpClient") ||
            context.TestProject.FilePath.Contains(".Api", StringComparison.OrdinalIgnoreCase))
            categories.UnionWith(["ApiTest", "IntegrationTest"]);

        if (Mentions("Playwright", "Selenium", "Page.GotoAsync")) categories.UnionWith(["UiTest", "EndToEndTest"]);

        if (Mentions("FsCheck", "Property")) categories.Add("PropertyTest");

        if (IsNamed("Smoke")) categories.Add("SmokeTest");

        if (IsNamed("Regression")) categories.Add("RegressionTest");

        if (Mentions("DbContext", "SqlConnection", "IHost", "Container", "Docker", "File.", "Directory."))
            categories.Add("IntegrationTest");

        if (categories.Count == 0) categories.Add("UnitTest");

        return categories.OrderBy(x => x, StringComparer.Ordinal).ToList();

        bool HasAttribute(params string[] names)
        {
            return attributes.Any(attribute =>
                names.Any(name => attribute.Contains(name, StringComparison.OrdinalIgnoreCase)));
        }

        bool Mentions(params string[] words)
        {
            return words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        }

        bool IsNamed(string word)
        {
            return context.Member.Name.Contains(word, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static List<string> MergeCategories(
        IReadOnlyCollection<string> deterministicCategories,
        IReadOnlyCollection<string> llmCategories)
    {
        var merged = new HashSet<string>(deterministicCategories, StringComparer.Ordinal);
        foreach (var category in llmCategories.Where(AllowedCategories.Contains)) merged.Add(category);

        if (merged.Count == 0) merged.Add("UnitTest");

        return merged.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    public static double GetDeterministicConfidence(IReadOnlyCollection<string> categories)
    {
        return categories.Count switch
        {
            0 => 0.40,
            1 => 0.60,
            2 => 0.68,
            _ => 0.72
        };
    }

    public static double GetHybridConfidence(IReadOnlyCollection<string> categories)
    {
        return Math.Min(0.95, 0.72 + categories.Count * 0.05);
    }

    public static string CreateFallbackIntent(string memberName)
    {
        var readableName = string.IsNullOrWhiteSpace(memberName)
            ? "the target behavior"
            : memberName.Replace('_', ' ').Trim();

        return $"Tests {readableName}; ensures the expected behavior holds.";
    }

    public static string NormalizeIntent(string intent)
    {
        var trimmed = intent.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return string.Empty;

        if (!trimmed.EndsWith('.')) trimmed += ".";

        return trimmed;
    }
}

internal sealed record TestMetadataDecision(
    List<string> Categories,
    string Intent,
    string Source,
    double? Confidence,
    string PromptVersion);

internal sealed class LlmMetadataResult
{
    public List<string> Categories { get; set; } = new();
    public string Intent { get; set; } = string.Empty;
    public double? Confidence { get; set; }
}

internal sealed class TestMemberContext
{
    public required MemberEntity Member { get; init; }
    public required ObjectEntity TestObject { get; init; }
    public required FileEntity TestFile { get; init; }
    public required CSharpProjectEntity TestProject { get; init; }
}
