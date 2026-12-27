namespace TestMap.Models.Testing;

/// <summary>The assertions of one test, or of all tests of one attempt, by what they check.</summary>
public sealed record AssertionCounts
{
    /// <summary>The version of the rules that decide what counts, its kind and the label.</summary>
    public const string RulesVersion = "strength-1";

    public static AssertionCounts None { get; } = new();

    public int Existence { get; init; }
    public int Boolean { get; init; }
    public int Value { get; init; }
    public int Error { get; init; }
    public int Containment { get; init; }
    public int Type { get; init; }
    public int Mock { get; init; }
    public int Snapshot { get; init; }

    /// <summary>Assertions whose kind isn't known.</summary>
    public int Unknown { get; init; }

    /// <summary>Assertions that can't fail, such as Assert.True(true). The label leaves them out.</summary>
    public int AlwaysTrue { get; init; }

    /// <summary>How many of the others stand in a helper method that the test calls.</summary>
    public int InHelpers { get; init; }

    public int Total =>
        Existence + Boolean + Value + Error + Containment + Type + Mock + Snapshot + Unknown + AlwaysTrue;

    public AssertionStrength Strength
    {
        get
        {
            var strongKinds = new[] { Value, Error, Containment, Type }.Count(count => count > 0);
            if (strongKinds > 1) return AssertionStrength.S3;
            if (Value > 0) return AssertionStrength.S1;
            if (strongKinds == 1) return AssertionStrength.S2;

            // An unknown assertion could be a strong one, so weak ones beside it settle nothing.
            if (Unknown > 0) return AssertionStrength.Unknown;
            if (Boolean > 0) return AssertionStrength.W3;
            if (Existence > 0) return AssertionStrength.W2;
            if (Mock > 0) return AssertionStrength.W4;
            return Snapshot > 0 ? AssertionStrength.W5 : AssertionStrength.W1;
        }
    }

    public static AssertionCounts One(AssertionKind kind)
    {
        return kind switch
        {
            AssertionKind.Existence => new AssertionCounts { Existence = 1 },
            AssertionKind.Boolean => new AssertionCounts { Boolean = 1 },
            AssertionKind.Value => new AssertionCounts { Value = 1 },
            AssertionKind.Error => new AssertionCounts { Error = 1 },
            AssertionKind.Containment => new AssertionCounts { Containment = 1 },
            AssertionKind.Type => new AssertionCounts { Type = 1 },
            AssertionKind.Mock => new AssertionCounts { Mock = 1 },
            AssertionKind.Snapshot => new AssertionCounts { Snapshot = 1 },
            _ => new AssertionCounts { Unknown = 1 }
        };
    }

    public static AssertionCounts operator +(AssertionCounts left, AssertionCounts right)
    {
        return new AssertionCounts
        {
            Existence = left.Existence + right.Existence,
            Boolean = left.Boolean + right.Boolean,
            Value = left.Value + right.Value,
            Error = left.Error + right.Error,
            Containment = left.Containment + right.Containment,
            Type = left.Type + right.Type,
            Mock = left.Mock + right.Mock,
            Snapshot = left.Snapshot + right.Snapshot,
            Unknown = left.Unknown + right.Unknown,
            AlwaysTrue = left.AlwaysTrue + right.AlwaysTrue,
            InHelpers = left.InHelpers + right.InHelpers
        };
    }

    /// <summary>The kinds that occur, as "value=2;error=1", in a fixed order.</summary>
    public string Describe()
    {
        var counts = new (string Name, int Count)[]
        {
            ("existence", Existence), ("boolean", Boolean), ("value", Value), ("error", Error),
            ("containment", Containment), ("type", Type), ("mock", Mock), ("snapshot", Snapshot),
            ("unknown", Unknown), ("always_true", AlwaysTrue)
        };
        return string.Join(';', counts.Where(x => x.Count > 0).Select(x => $"{x.Name}={x.Count}"));
    }
}
