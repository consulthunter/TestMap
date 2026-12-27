namespace TestMap.Models.Configuration.Testing.Generation;

/// <summary>
/// How candidate methods are ordered. The numbers are fixed because a config may use them instead of the
/// names: 1 was RiskWeighted, which version 4 removed (see RetiredConfigValues).
/// </summary>
public enum TargetSelectionStrategy
{
    Existing = 0,
    MetricDrivenImprovement = 2
}
