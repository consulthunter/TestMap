using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Services.ModelCalls;
using TestMap.Services.TestGeneration.Patches;

namespace TestMap.Services.AgentTools;

/// <summary>
/// Has an agent write a patch. It writes down what the agent is asked, runs it, and collects what it changed and what its log
/// says. A run that fails is a patch with a problem, so that it is on record like any other.
/// </summary>
public sealed class AgentPatchWriter(
    IAgentToolRunner runner, IAgentToolEnvironmentResolver environments, AgentPatchOptions options) : IPatchWriter<AgentPatch>
{
    public async Task WriteAsync(PatchTask task, IPatchTrial<AgentPatch> trial, CancellationToken cancellationToken = default)
    {
        var environment = environments.Resolve(options.Tool, options.Providers, options.Generation);
        if (!environment.IsValid)
            throw new InvalidOperationException(
                $"Tool '{options.Tool.Id}' is missing required secret(s): {string.Join(", ", environment.MissingRequiredSecrets)}");

        for (var number = 1; number <= options.Attempts; number++)
        {
            var attempt = new PatchAttempt(number);
            var place = await trial.StartAsync(attempt, cancellationToken);
            var request = new ToolRunRequest
            {
                AttemptId = place.AttemptId,
                TimeoutSeconds = options.Tool.TimeoutMinutes * 60,
                ToolConfig = options.Tool,
                WorkspacePath = options.WorkspacePath,
                ArtifactPath = place.LogFolder,
                ResolvedEnvironment = environment.NormalizedVars,
                RepositoryImage = options.RepositoryImage
            };
            var feedback = await trial.TryAsync(await RunAsync(task, attempt, request, cancellationToken), cancellationToken);
            if (feedback.Enough) return;
        }
    }

    private async Task<AgentPatch> RunAsync(
        PatchTask task, PatchAttempt attempt, ToolRunRequest request, CancellationToken cancellationToken)
    {
        var tool = options.Tool;
        var patch = new AgentPatch { Attempt = attempt, Status = ToolRunStatus.ToolCrashed };
        try
        {
            var card = AgentTaskCard.Create(
                task, options.WorkspacePath, await runner.FindWorkspaceFolderAsync(tool, cancellationToken));
            await card.WriteAsync(Path.Combine(options.WorkspacePath, ".testmap"), cancellationToken);
            await card.WriteAsync(request.ArtifactPath, cancellationToken);

            var preparation = await runner.PrepareAsync(request, cancellationToken);
            if (!preparation.Success) throw new InvalidOperationException(preparation.ErrorMessage);
            patch = patch with { ImageName = preparation.ImageName ?? string.Empty };

            var run = await runner.RunAsync(request, cancellationToken);
            patch = patch with
            {
                ExitCode = run.ExitCode,
                WritingTime = run.Elapsed,
                ToolVersion = run.ToolVersion ?? string.Empty,
                EstimatedPromptTokens = EstimateTokens(card.Prompt),
                ReportedModel = AgentUsageReader.ReadModel(request.ArtifactPath, tool.Family) ?? string.Empty,
                Tokens = TokensOf(run, request.ArtifactPath)
            };
            patch = run.TimedOut
                ? patch with
                {
                    Status = ToolRunStatus.TimedOut,
                    RunProblem = $"Tool '{tool.Id}' timed out after {request.TimeoutSeconds} seconds."
                }
                : await CollectAsync(patch, request, cancellationToken);
        }
        catch (Exception problem)
        {
            patch = patch with { Status = ToolRunStatus.ToolCrashed, RunProblem = problem.Message };
        }

        return patch with
        {
            CompletedAt = DateTime.UtcNow,
            Problem = ProblemOf(patch),
            Steps = AgentLogSteps.Read(request.ArtifactPath, tool.Family)
        };
    }

    private async Task<AgentPatch> CollectAsync(
        AgentPatch patch, ToolRunRequest request, CancellationToken cancellationToken)
    {
        var collected = await runner.CollectAsync(request, cancellationToken);
        var changed = AgentToolChangedPathFilter.Filter(collected.ChangedFiles);
        return patch with
        {
            Status = patch.ExitCode != 0 ? ToolRunStatus.ToolCrashed
                : changed.Count == 0 ? ToolRunStatus.CompletedNoChange
                : ToolRunStatus.Completed,
            RunProblem = patch.ExitCode == 0 ? null : $"Tool '{options.Tool.Id}' exited with code {patch.ExitCode}.",
            ChangedFiles = changed,
            LeftOut = collected.LeftOut,
            DeletedFiles = AgentToolChangedPathFilter.CountIncludedDeletedFiles(collected.GitStatusAfter)
        };
    }

    /// <summary>What the agent itself reports is only used for an agent whose calls nobody counted.</summary>
    private TokenUse TokensOf(ToolRunResult run, string logFolder)
    {
        var usage = run.ModelAnswers == null
            ? AgentUsageReader.Read(logFolder, options.Tool.Family)
            : run.Usage is { } counted
                ? new AgentUsage(
                    AgentUsageReader.ClampToInt(counted.Input),
                    AgentUsageReader.ClampToInt(counted.Output),
                    TokenUsageVocabulary.ModelAnswers)
                : null;
        return new TokenUse(
            usage?.InputTokens,
            usage?.OutputTokens,
            TokenUsageVocabulary.Classify(usage?.InputTokens, usage?.OutputTokens, applicable: true, estimated: false),
            usage?.Source,
            TokenUsageVocabulary.Policy);
    }

    private static PatchProblem? ProblemOf(AgentPatch patch)
    {
        return patch.Status == ToolRunStatus.Completed
            ? null
            : new PatchProblem(
                TestFailureKind.Generation,
                "tool",
                patch.Status.ToString(),
                patch.RunProblem ?? "The agent changed nothing.");
    }

    private static int EstimateTokens(string prompt)
    {
        return string.IsNullOrWhiteSpace(prompt) ? 0 : Math.Max(1, (int)Math.Ceiling(prompt.Length / 4.0));
    }
}
