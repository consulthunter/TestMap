namespace TestMap.Models.Testing;

public class TestRunModel
{
    public int DbId { get; set; }
    public int DbProjectId { get; set; }
    public string RunId { get; set; } = "";
    public string RunDate { get; set; } = "";
    public bool Success { get; set; }
    public int Coverage { get; set; }
    public double? MutationScore { get; set; }
    public string LogPath { get; set; } = "";
    public List<TestResultModel> Results { get; set; } = new();
    public FailureAnalysisModel? FailureAnalysis { get; set; }
    public string ReportRole { get; set; } = TestReportRole.AttemptMeasurement;

    /// <summary>The rules that this run decided with, see Docs/reference/rules.md.</summary>
    public string RulesVersion { get; set; } = TestMap.Rules.RuleVersions.All;
}
