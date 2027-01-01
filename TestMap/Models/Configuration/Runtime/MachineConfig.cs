namespace TestMap.Models.Configuration.Runtime;

/// <summary>
/// How the processors and the memory of Docker are divided. What is left out is worked out from what Docker has.
/// </summary>
public class MachineConfig
{
    /// <summary>Kept back for TestMap, which reads the code, and for Docker itself.</summary>
    public int? KeepProcessors { get; set; }

    public int? KeepMemoryGb { get; set; }

    /// <summary>
    /// For all agents together. Mutation testing never uses them, so neither waits for the other. With 0, an agent counts as a
    /// build: mutation testing then waits until every agent is done.
    /// </summary>
    public int? AgentProcessors { get; set; }

    public int ProcessorsPerAgent { get; set; } = 2;

    /// <summary>For each build and each test run. As many run at once as there is room for.</summary>
    public int ProcessorsPerBuild { get; set; } = 4;
}
