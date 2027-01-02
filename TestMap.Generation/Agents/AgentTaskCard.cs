using System.Text;
using System.Text.Json;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Configuration;

namespace TestMap.Generation.Agents;

public sealed class TaskCard
{
    /// <summary>The name of the task.</summary>
    public string Task { get; init; } = string.Empty;
    public string TargetMemberName { get; init; } = string.Empty;
    public string TargetMemberSignature { get; init; } = string.Empty;
    public string TargetMemberWeakness { get; init; } = string.Empty;
    public string AccessStrategy { get; init; } = string.Empty;
    public IReadOnlyList<string> MappedTests { get; init; } = [];
    public IReadOnlyList<string> Constraints { get; init; } = [];
}

/// <summary>What an agent is told: its prompt, and the same as data.</summary>
public sealed class AgentTaskCard
{
    /// <summary>What the prompts of agents look like. It goes up when they change.</summary>
    public const string Version = "agent-tool-task-card-v3";

    /// <summary>The same for a task that has a test changed, whose prompt has the test and what is wrong with it.</summary>
    public const string ChangeVersion = "agent-tool-change-card-v1";

    /// <summary>The same for a task about a group of tests.</summary>
    public const string GroupVersion = "agent-tool-group-card-v1";

    public static string VersionFor(TaskChanges changes)
    {
        return changes.Executor switch
        {
            TestActionExecutorMode.ReplaceTest => ChangeVersion,
            TestActionExecutorMode.ReplaceTestGroup => GroupVersion,
            _ => Version
        };
    }

    public TaskCard Card { get; init; } = new();
    public string Prompt { get; init; } = string.Empty;
    public string EvidenceSummary { get; init; } = string.Empty;

    /// <param name="workspacePath">The checkout.</param>
    /// <param name="workspaceFolder">Where the agent finds it.</param>
    public static AgentTaskCard Create(PatchTask task, string workspacePath, string workspaceFolder)
    {
        var context = task.Candidate;
        return new AgentTaskCard
        {
            Card = new TaskCard
            {
                Task = task.Name,
                TargetMemberName = context.Method.MethodName,
                TargetMemberSignature = context.MethodSignature,
                TargetMemberWeakness = task.ToChange?.Problem ?? context.CoverageGapSummary,
                AccessStrategy = context.AccessPathSummary,
                MappedTests = new[] { context.Method.ExistingTestMethodName, context.TestLocation?.TestFilePath }
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Cast<string>()
                    .Distinct()
                    .ToList(),
                Constraints = task.MayChange.Constraints
            },
            Prompt = BuildPrompt(task, workspacePath, workspaceFolder),
            EvidenceSummary = BuildEvidenceSummary(context)
        };
    }

    /// <summary>Writes task-card.json, prompt.md and evidence-summary.md into a folder, which is made when it is missing.</summary>
    public async Task WriteAsync(string folder, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        var options = ConfigJsonSerializer.CreateOptions();
        options.WriteIndented = true;
        await File.WriteAllTextAsync(
            Path.Combine(folder, "task-card.json"), JsonSerializer.Serialize(Card, options), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "prompt.md"), Prompt, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "evidence-summary.md"), EvidenceSummary, cancellationToken);
    }

    private static string BuildPrompt(PatchTask task, string workspacePath, string workspaceFolder)
    {
        var context = task.Candidate;
        var chosen = task.Chosen;
        var builder = new StringBuilder();
        builder.AppendLine("You are running inside a TestMap agentic tool evaluation.");
        builder.AppendLine();
        builder.AppendLine($"Task: {task.MayChange.Instruction}");
        builder.AppendLine(task.MayChange.Limits);
        builder.AppendLine("Leave your changes uncommitted in the working tree; do not run git commit.");
        builder.AppendLine();
        if (chosen.SubjectKind == SubjectKind.Test)
            builder.AppendLine($"Target test: {chosen.ExistingTestMethodName}");
        else if (chosen.SubjectName != null)
            builder.AppendLine($"Target{(chosen.SubjectKind == SubjectKind.TestGroup ? " tests" : string.Empty)}: {chosen.SubjectName}");
        builder.AppendLine($"Target method: {context.Method.MethodName}");
        builder.AppendLine($"Signature: {context.MethodSignature}");
        builder.AppendLine($"Containing class: {context.ContainingClass}");
        builder.AppendLine($"Source file: {ToContainerPath(context.SourceFilePath, workspacePath, workspaceFolder)}");
        builder.AppendLine($"Source project: {ToContainerPath(context.SourceProjectPath, workspacePath, workspaceFolder)}");
        builder.AppendLine($"Test project: {ToContainerPath(context.TestProjectPath, workspacePath, workspaceFolder)}");
        // The script for aider reads these two lines.
        builder.AppendLine($"Test file: {ToContainerPath(context.TestFilePath, workspacePath, workspaceFolder)}");
        if (context.TestLocation == null && !File.Exists(context.TestFilePath))
            builder.AppendLine("The test file doesn't exist yet. Create it.");
        builder.AppendLine($"Test framework: {(context.TestFramework.Length > 0 ? context.TestFramework : "unknown, see the existing tests")}");
        builder.AppendLine();
        builder.AppendLine("Constructors:");
        builder.AppendLine(context.ConstructorSignatures);
        builder.AppendLine();
        if (task.ToChange is { } test)
        {
            builder.AppendLine(test.Group == null
                ? "What is wrong with the target test:"
                : "What mutation testing found out about the target tests:");
            builder.AppendLine(test.Problem);
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("Coverage gap:");
            builder.AppendLine(context.CoverageGapSummary);
            builder.AppendLine();
            builder.AppendLine("Mutation summary:");
            builder.AppendLine(context.MutationSummary);
            builder.AppendLine();
        }

        builder.AppendLine("Relevant test support context:");
        builder.AppendLine(context.TestSupportContext);
        builder.AppendLine();
        builder.AppendLine(task.ToChange switch
        {
            null => "Example or mapped test:",
            { Group: null } => "The target test:",
            _ => "The target tests:"
        });
        builder.AppendLine(task.ToChange?.Code ?? context.ExampleTest);

        return builder.ToString();
    }

    private static string ToContainerPath(string? path, string workspacePath, string workspaceFolder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(workspacePath))
            return path ?? string.Empty;

        var fullPath = Path.GetFullPath(path);
        var fullWorkspace = Path.GetFullPath(workspacePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullPath, fullWorkspace, comparison))
            return workspaceFolder;

        var workspacePrefix = fullWorkspace + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(workspacePrefix, comparison))
            return path;

        var relative = Path.GetRelativePath(fullWorkspace, fullPath)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');

        return $"{workspaceFolder}/{relative}";
    }

    private static string BuildEvidenceSummary(CandidateMethodContext context)
    {
        return string.Join(
            Environment.NewLine,
            [
                $"Context evidence: {context.ContextEvidenceKind}",
                context.ContextEvidenceSummary,
                $"Access path: {context.AccessPathSummary}",
                $"Constructors:{Environment.NewLine}{context.ConstructorSignatures}",
                $"Dependencies: {context.TestDependencies}"
            ]);
    }
}
