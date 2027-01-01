namespace TestMap.Services.TestExecution.Machine;

public enum MachineWork
{
    /// <summary>A build, a test run, the merging of coverage, or the building of an image.</summary>
    Build,
    Mutation,
    Agent
}

/// <summary>
/// Lets work start when there is room for it. Mutation testing has the machine for itself, except for the processors of the agents,
/// and nothing new starts before it once it waits.
/// </summary>
public sealed class MachineGate
{
    /// <summary>The one for all repositories of this process.</summary>
    public static MachineGate Shared { get; } = new();

    private readonly Lock _lock = new();
    private readonly List<(MachineTurn Turn, int AtOnce, TaskCompletionSource Start)> _waiting = [];
    private readonly List<MachineTurn> _running = [];

    /// <param name="atOnce">How many of this kind there is room for.</param>
    public async Task<MachineTurn> EnterAsync(
        MachineWork work, int atOnce, string name, CancellationToken cancellationToken = default)
    {
        var turn = new MachineTurn(this, work, name);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _waiting.Add((turn, atOnce, start));
            StartWhatFits();
        }

        try
        {
            await start.Task.WaitAsync(cancellationToken);
            return turn;
        }
        catch
        {
            lock (_lock)
            {
                _waiting.RemoveAll(x => x.Turn == turn);
                _running.Remove(turn);
                StartWhatFits();
            }

            throw;
        }
    }

    internal void Leave(MachineTurn turn)
    {
        lock (_lock)
        {
            turn.EndedAt = DateTimeOffset.UtcNow;
            _running.Remove(turn);
            StartWhatFits();
        }
    }

    private void StartWhatFits()
    {
        // Mutation testing first, and otherwise whoever has waited longest.
        foreach (var next in _waiting.OrderBy(x => x.Turn.Work == MachineWork.Mutation ? 0 : 1).ToList())
        {
            if (!Fits(next.Turn.Work, next.AtOnce)) continue;
            _waiting.Remove(next);
            next.Turn.StartedAt = DateTimeOffset.UtcNow;
            foreach (var other in _running)
            {
                other.Meets(next.Turn);
                next.Turn.Meets(other);
            }

            _running.Add(next.Turn);
            next.Start.SetResult();
        }
    }

    private bool Fits(MachineWork work, int atOnce)
    {
        return work switch
        {
            MachineWork.Agent => Count(MachineWork.Agent) < atOnce,
            MachineWork.Mutation => Count(MachineWork.Mutation) + Count(MachineWork.Build) == 0,
            _ => Count(MachineWork.Mutation) == 0 && Count(MachineWork.Build) < atOnce &&
                 _waiting.All(x => x.Turn.Work != MachineWork.Mutation)
        };
    }

    private int Count(MachineWork work)
    {
        return _running.Count(x => x.Work == work);
    }
}

/// <summary>The time that some work has on the machine, until it is disposed.</summary>
public sealed class MachineTurn(MachineGate gate, MachineWork work, string name)
{
    private readonly HashSet<string> _beside = new(StringComparer.Ordinal);
    private int _hasLeft;

    public MachineWork Work => work;
    public DateTimeOffset AskedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset StartedAt { get; internal set; }
    public DateTimeOffset EndedAt { get; internal set; }
    public TimeSpan Waited => StartedAt - AskedAt;

    /// <summary>The names of everything that ran at the same time, also for a moment. Complete once it has left.</summary>
    public IReadOnlyList<string> Beside => _beside.Order(StringComparer.Ordinal).ToList();

    public void Leave()
    {
        if (Interlocked.Exchange(ref _hasLeft, 1) == 0) gate.Leave(this);
    }

    /// <summary>Only the gate calls this, one at a time.</summary>
    internal void Meets(MachineTurn other)
    {
        _beside.Add(other.Name);
    }

    public string Name => name;
}
