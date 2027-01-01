using System.Diagnostics;

namespace TestMap.Services.TestExecution.Machine;

/// <summary>Measures how long work took, without the time that it waited for its turns on the machine.</summary>
/// <param name="waited">How long the repository has waited so far.</param>
public sealed class WorkStopwatch(Func<TimeSpan> waited)
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly TimeSpan _waitedBefore = waited();
    private TimeSpan? _waitedAfter;

    public TimeSpan Elapsed
    {
        get
        {
            var elapsed = _stopwatch.Elapsed - ((_waitedAfter ?? waited()) - _waitedBefore);
            return elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        }
    }

    public void Stop()
    {
        _stopwatch.Stop();
        _waitedAfter ??= waited();
    }
}
