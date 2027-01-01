namespace TestMap.Generation.ModelCalls;

/// <summary>The tokens that a model server said one answer took.</summary>
/// <param name="Input">All that went in, also what the server had cached.</param>
/// <param name="Output">All that came out, also what was thought and not shown.</param>
public sealed record ModelUsage(long Input, long Output);

/// <summary>
/// Adds up the calls of one attempt. <see cref="ModelProxy"/> counts the calls of an agent with it, and
/// <see cref="UsageHandler"/> those of a model, so the two mean the same.
/// </summary>
public sealed class ModelUsageCounter
{
    private readonly Lock _lock = new();
    private long _input;
    private long _output;
    private int _answers;
    private int _withoutUsage;

    /// <param name="usage">Null when the answer didn't say.</param>
    public void Add(ModelUsage? usage)
    {
        lock (_lock)
        {
            _answers++;
            if (usage == null) _withoutUsage++;
            _input += usage?.Input ?? 0;
            _output += usage?.Output ?? 0;
        }
    }

    public int Answers
    {
        get
        {
            lock (_lock) return _answers;
        }
    }

    /// <summary>The sum, or null when there was no answer, or one of them didn't say what it took.</summary>
    public ModelUsage? Total
    {
        get
        {
            lock (_lock) return _answers > 0 && _withoutUsage == 0 ? new ModelUsage(_input, _output) : null;
        }
    }
}
