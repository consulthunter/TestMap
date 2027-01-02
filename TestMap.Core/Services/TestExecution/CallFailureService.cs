using TestMap.Rules;
using TestMap.Models.Results;

namespace TestMap.Services.TestExecution;

public class CallFailureService
{
    public FailureAnalysisModel? Analyze(string? logs, string? processDiagnostics = null)
    {
        return OutcomeRules.FailedRun(logs, processDiagnostics);
    }
}
