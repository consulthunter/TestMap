using TestMap.Generation;

namespace TestMap.Experiments.Tasks;

/// <summary>An existing test, or a group of them, that a task has changed, and what the change is checked for.</summary>
/// <param name="TestMemberId">The test as the repository has it. Of a group, the one that stands for it.</param>
/// <param name="Smells">The ones that have to go. None for a group.</param>
/// <param name="Asked">What a model or an agent is told.</param>
/// <param name="Group">The tests of the group. Null when it is about one test.</param>
public sealed record TestChange(
    int TestMemberId, IReadOnlyList<string> Smells, TestToChange Asked, IReadOnlyList<int>? Group = null);
