namespace TestMap.Models.AgentTools;

/// <summary>One thing that an agent did, as its log has it.</summary>
/// <param name="Name">The name of the tool it used, or <c>prompt</c>, <c>message</c> or <c>reasoning</c>.</param>
/// <param name="Prompt">What was passed: the task for the agent, or what the agent passed to the tool.</param>
/// <param name="Response">What came back: the agent's text, or what the tool answered.</param>
public sealed record ToolStep(string Name, string? Prompt, string? Response, bool Success = true);
