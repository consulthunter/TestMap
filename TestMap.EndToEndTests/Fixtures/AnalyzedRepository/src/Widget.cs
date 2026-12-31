namespace N;

public interface IPrice
{
    decimal Of(int amount);
}

/// <summary>A widget with what the analysis has to tell apart: overloads, a generic method, a property and a private helper.</summary>
public class Widget(IPrice price) : IDisposable
{
    private readonly List<string> _names = [];

    public int Count => _names.Count;

    public bool IsClosed { get; private set; }

    public void Add(string name)
    {
        if (IsClosed) throw new InvalidOperationException("closed");
        _names.Add(Clean(name));
    }

    public void Add(IEnumerable<string> names)
    {
        foreach (var name in names) Add(name);
    }

    public decimal Total(int discount = 0)
    {
        var total = price.Of(Count);
        return discount switch
        {
            < 0 or > 100 => throw new ArgumentOutOfRangeException(nameof(discount)),
            0 => total,
            _ => total * (100 - discount) / 100
        };
    }

    public T Read<T>(Func<IReadOnlyList<string>, T> read)
    {
        return read(_names);
    }

    public void Dispose()
    {
        IsClosed = true;
        GC.SuppressFinalize(this);
    }

    private static string Clean(string name)
    {
        return string.IsNullOrWhiteSpace(name) ? "unnamed" : name.Trim();
    }
}
