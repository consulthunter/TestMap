using TestMap.Models.AgentTools;
using TestMap.Services.AgentTools;

namespace TestMap.UnitTests.AgentTools;

[Trait("Category", "Unit")]
public sealed class AgentLogStepsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap-agent-steps-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void Read_Claude_PutsTheAnswerOfAToolToItsCall()
    {
        var steps = Read("claude", "claude.events.jsonl", """
            {"type":"system","subtype":"init"}
            {"type":"assistant","message":{"content":[{"type":"text","text":"I look at the class."},{"type":"tool_use","id":"a","name":"Read","input":{"path":"A.cs"}},{"type":"tool_use","id":"b","name":"Bash","input":{"command":"dotnet test"}}]}}
            {"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"b","content":"1 failed","is_error":true}]}}
            {"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"a","content":[{"type":"text","text":"class A"},{"type":"text","text":"{ }"}]}]}}
            {"type":"result","result":"Done"}
            """);

        Assert.Equal(
        [
            new ToolStep("message", null, "I look at the class."),
            new ToolStep("Read", """{"path":"A.cs"}""", "class A\n{ }"),
            new ToolStep("Bash", """{"command":"dotnet test"}""", "1 failed", false)
        ], steps);
    }

    [Fact]
    public void Read_Codex_HasCommandsAndFileChanges()
    {
        var steps = Read("codex", "codex.events.jsonl", """
            {"type":"item.started","item":{"type":"command_execution","command":"ls"}}
            {"type":"item.completed","item":{"type":"command_execution","command":"ls","aggregated_output":"A.cs","exit_code":0,"status":"completed"}}
            {"type":"item.completed","item":{"type":"command_execution","command":"dotnet test","aggregated_output":"error","exit_code":1,"status":"failed"}}
            {"type":"item.completed","item":{"type":"file_change","changes":[{"path":"T.cs","kind":"update"}],"status":"completed"}}
            {"type":"item.completed","item":{"type":"agent_message","text":"Done."}}
            """);

        Assert.Equal(
        [
            new ToolStep("command_execution", "ls", "A.cs"),
            new ToolStep("command_execution", "dotnet test", "error", false),
            new ToolStep("file_change", """[{"path":"T.cs","kind":"update"}]""", null),
            new ToolStep("message", null, "Done.")
        ], steps);
    }

    [Fact]
    public void Read_Gemini_PutsThePiecesOfAMessageTogether()
    {
        var steps = Read("gemini", "gemini.events.jsonl", """
            {"type":"message","role":"user","content":"the prompt"}
            {"type":"message","role":"assistant","content":"I ","delta":true}
            {"type":"message","role":"assistant","content":"look.","delta":true}
            {"type":"tool_use","tool_name":"read_file","tool_id":"1","parameters":{"path":"A.cs"}}
            {"type":"tool_result","tool_id":"1","status":"success","output":"class A"}
            {"type":"message","role":"assistant","content":"Done.","delta":true}
            """);

        Assert.Equal(
        [
            new ToolStep("message", null, "I look."),
            new ToolStep("read_file", """{"path":"A.cs"}""", "class A"),
            new ToolStep("message", null, "Done.")
        ], steps);
    }

    [Fact]
    public void Read_MiniSweAgent_LeavesOutThePromptOfItsTrajectory()
    {
        var steps = Read("mini-swe-agent", "mini-swe-agent-trajectory.json", """
            {"messages":[
              {"role":"system","content":"You are"},{"role":"user","content":"the task"},
              {"role":"assistant","content":"I look.","tool_calls":[{"id":"1","function":{"name":"bash","arguments":"{\"command\":\"ls\"}"}}]},
              {"role":"tool","tool_call_id":"1","content":"A.cs"},
              {"role":"assistant","content":"```ls```"},{"role":"user","content":"T.cs"}]}
            """);

        Assert.Equal(
        [
            new ToolStep("message", null, "I look."),
            new ToolStep("bash", """{"command":"ls"}""", "A.cs"),
            new ToolStep("message", null, "```ls```"),
            new ToolStep("tool", null, "T.cs")
        ], steps);
    }

    /// <summary>An agent that was stopped leaves half a line, and a tool without an answer.</summary>
    [Fact]
    public void Read_ACutOffLog_KeepsWhatWasDone()
    {
        File.WriteAllText(Path.Combine(_folder, "prompt.md"), "Write a test.");

        var steps = Read("claude", "claude.events.jsonl", """
            not a line of the log
            {"type":"assistant","message":{"content":[{"type":"tool_use","id":"a","name":"Bash","input":{}}]}}
            {"type":"assistant","message":{"content":[{"type":"te
            """);

        Assert.Equal([new ToolStep("prompt", "Write a test.", null), new ToolStep("Bash", "{}", null, false)], steps);
    }

    [Fact]
    public void Read_ALongText_IsCut()
    {
        File.WriteAllText(Path.Combine(_folder, "prompt.md"), new string('x', AgentLogSteps.MaxTextLength + 5));

        var step = Assert.Single(AgentLogSteps.Read(_folder, "aider"));

        Assert.Equal(new string('x', AgentLogSteps.MaxTextLength) + "\n[5 more characters are in the log]", step.Prompt);
    }

    [Theory]
    [InlineData("aider")]
    [InlineData("claude")]
    [InlineData("mini-swe-agent")]
    public void Read_WithoutFiles_HasNoSteps(string agent)
    {
        Assert.Empty(AgentLogSteps.Read(_folder, agent));
        Assert.Empty(AgentLogSteps.Read(Path.Combine(_folder, "missing"), agent));
    }

    private IReadOnlyList<ToolStep> Read(string agent, string file, string log)
    {
        File.WriteAllText(Path.Combine(_folder, file), log);
        return AgentLogSteps.Read(_folder, agent);
    }
}
