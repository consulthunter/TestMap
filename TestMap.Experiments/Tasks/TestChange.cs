using TestMap.Generation;

namespace TestMap.Experiments.Tasks;

/// <summary>An existing test that a task has changed, and what the change is checked for.</summary>
/// <param name="TestMemberId">The test as the repository has it.</param>
/// <param name="Smells">The ones that have to go.</param>
/// <param name="Asked">What a model or an agent is told.</param>
public sealed record TestChange(int TestMemberId, IReadOnlyList<string> Smells, TestToChange Asked);
