using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Entities.Testing;

public class TestRunEntity
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public string RunId { get; set; } = string.Empty;
    public string RunDate { get; set; } = string.Empty;
    public bool Success { get; set; }
    public int Coverage { get; set; }
    public double? MutationScore { get; set; }
    public string LogPath { get; set; } = string.Empty;
    public FailureAnalysisModel? FailureAnalysis { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string ReportRole { get; set; } = TestReportRole.AttemptMeasurement;
    public string RulesVersion { get; set; } = string.Empty;

    public virtual ICollection<TestResultEntity> Results { get; set; } = new List<TestResultEntity>();
    public virtual ICollection<CoverageReportEntity> CoverageReports { get; set; } = new List<CoverageReportEntity>();
    public virtual ICollection<MutationTestingReportEntity> MutationTestingReports { get; set; } =
        new List<MutationTestingReportEntity>();
}
