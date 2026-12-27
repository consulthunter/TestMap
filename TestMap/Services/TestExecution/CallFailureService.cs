using TestMap.Models.Results;
using TestMap.Rules;

namespace TestMap.Services.TestExecution;

public class CallFailureService
{
    public FailureAnalysisModel? Analyze(string? logs, string? processDiagnostics = null)
    {
        return OutcomeRules.FailedRun(logs, processDiagnostics);
    }
}
