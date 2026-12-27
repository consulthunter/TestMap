namespace TestMap.Models.Configuration;

public sealed class ExperimentResumeConfig
{
    public bool Enabled { get; set; } = true;
    public string? ResumeRunId { get; set; }
    public int RunningAttemptTimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// Whether a resumed run re-executes matrix items whose earlier attempt ended Failed (a tool
    /// timeout, crash or non-zero exit). Off keeps the recorded failure as the item's outcome, so
    /// a resume finishes the remaining work without retrying failures until they succeed.
    /// </summary>
    public bool RetryFailed { get; set; } = true;
    public bool RewriteResultsFileOnResume { get; set; } = false;
}
