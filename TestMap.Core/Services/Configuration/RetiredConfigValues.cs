using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Services.Configuration;

/// <summary>
/// Setting values that version 3 accepted and version 4 removed. A config that still uses one stops with
/// what happened to it, instead of a list of allowed values that says nothing about why it is gone.
/// </summary>
internal static class RetiredConfigValues
{
    private sealed record RetiredValue(Type EnumType, string Name, int Number, string Message);

    private static readonly RetiredValue[] Values =
    [
        new(
            typeof(TargetSelectionStrategy),
            "RiskWeighted",
            1,
            "The candidate selection strategy 'risk-weighted' was removed in TestMap 4, together with the risk " +
            "score. Use 'metric-driven-improvement' or 'existing', or run this config with TestMap 3."),
        new(
            typeof(MetricDrivenMetric),
            "FlakyTestCount",
            8,
            "The metric 'flaky-test-count' was removed in TestMap 4. It never had a value other than 0. Choose " +
            "another metric, such as 'mutation-score'.")
    ];

    public static string? FindMessage(Type enumType, string normalizedName)
    {
        return Values.FirstOrDefault(value =>
            value.EnumType == enumType &&
            value.Name.Equals(normalizedName, StringComparison.OrdinalIgnoreCase))?.Message;
    }

    public static string? FindMessage(Type enumType, int number)
    {
        return Values.FirstOrDefault(value => value.EnumType == enumType && value.Number == number)?.Message;
    }
}
