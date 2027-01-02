using System.Globalization;
using System.Text;
using System.Text.Json;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Models.Testing;
using TestMap.Services.Targets;

namespace TestMap.Experiments.Reporting;

/// <summary>
/// Writes the results of an experiment. While a repository runs, its rows go to files of its own. They are joined with the rows
/// of the others when it has ended, so that repositories and runs that share a results file never write to it together.
/// </summary>
public sealed class ExperimentResultsWriter : IExperimentResultsWriter, IDisposable
{
    public const string DefaultResultsDirectory = "Output";
    public const string DefaultResultsFileName = "experiment-results.csv";
    private static readonly string[] RowKinds = ["attempt", "generated_test", "test_result"];

    private readonly HashSet<string> _writtenKeys = new(StringComparer.Ordinal);
    private Part? _part;

    private static readonly string[] Headers =
    [
        "results_schema_version",
        "row_kind",
        "attempt_id",
        "experiment_run_id",
        "experiment_run_uid",
        "experiment_series_id",
        "candidate_list",
        "candidate_list_sha256",
        "producer_lane",
        "tool_id",
        "tool_run_status",
        "tool_validation_outcome",
        "tool_artifact_path",
        "tool_changed_files_count",
        "tool_production_files_changed",
        "tool_test_files_changed",
        "tool_project_files_changed",
        "tool_deleted_files_count",
        "tool_attempt_id",
        "tool_attempt_targeted_baseline_id",
        "tool_post_attempt_test_run_id",
        "repo_url",
        "repo_owner",
        "repo_name",
        "commit_hash",
        "target_id",
        "repository_identity",
        "requested_commit",
        "resolved_commit",
        "target_manifest_sha256",
        "target_source_sha256",
        "provenance_policy_version",
        "workspace_integrity_status",
        "run_date",
        "task",
        "subject_kind",
        "subject_name",
        "coverage_gap",
        "mutation_gap",
        "gap_group",
        "target_selection_strategy",
        "generation_approach",
        "source_method_mi",
        "source_method_cc",
        "source_method_coupling",
        "source_method_dit",
        "source_method_sloc",
        "source_method_eloc",
        "baseline_test_mi",
        "baseline_test_cc",
        "baseline_test_coupling",
        "baseline_test_dit",
        "baseline_test_sloc",
        "baseline_test_eloc",
        "generated_test_mi",
        "generated_test_cc",
        "generated_test_coupling",
        "generated_test_dit",
        "generated_test_sloc",
        "generated_test_eloc",
        "baseline_test_smells",
        "generated_test_smells",
        "provider",
        "model",
        "context_mode",
        "budget_mode",
        "ablation_variant_id",
        "steps_included",
        "source_member_visibility",
        "access_strategy",
        "access_path_member_ids",
        "test_mapping_count",
        "setup_binding_count",
        "attempt_number",
        "repair_attempt_number",
        "source_member_id",
        "source_method_name",
        "source_method_signature",
        "source_method_baseline_coverage",
        "source_method_complexity",
        "baseline_test_state",
        "baseline_test_method",
        "generated_test_method_name",
        "generated_test_compiled",
        "generated_test_executed",
        "generated_test_passed",
        "coverage_before",
        "coverage_after",
        "coverage_delta",
        "mutation_score_before",
        "mutation_score_after",
        "mutation_score_delta",
        "mutant_killed",
        "outcome_classification",
        "task_succeeded",
        "task_checks",
        "validated_success",
        "validated_evidence_positive",
        "validated_low_impact",
        "impact_evaluable",
        "metric_improved",
        "positive_impact",
        "produced_change",
        "coverage_measurement_status",
        "mutation_measurement_status",
        "impact_measurement_status",
        "impact_attribution",
        "measurement_policy_version",
        "assertion_count",
        "assertion_strength",
        "assertion_kinds",
        "assertion_basis",
        "assertion_strength_rules",
        "tool_observed_outcome",
        "failure_kind",
        "failure_stage",
        "failure_category",
        "failure_summary",
        "roslyn_validation_succeeded",
        "roslyn_validation_skipped",
        "roslyn_diagnostics_before_raw_count",
        "roslyn_diagnostics_after_raw_count",
        "new_actionable_roslyn_diagnostics_count",
        "new_roslyn_diagnostics",
        "usage_available",
        "usage_status",
        "usage_source",
        "usage_policy_version",
        "input_tokens",
        "output_tokens",
        "estimated_prompt_tokens",
        "total_tokens",
        "cumulative_input_tokens",
        "cumulative_output_tokens",
        "cumulative_tokens",
        "generation_duration_seconds",
        "validation_duration_seconds",
        "total_attempt_duration_seconds",
        "baseline_test_execution_time_ms",
        "generated_test_execution_time_ms",
        "prompt_version",
        "generation_attempt_id",
        "test_execution_id",
        "generated_test_member_id",
        "test_result_id",
        "resume_stable_key"
    ];

    public async Task WriteAsync(
        ExperimentRun experimentRun,
        IReadOnlyList<ExperimentResultFileRow> rows,
        CancellationToken cancellationToken = default)
    {
        var attemptRows = rows.Where(x => x.RowKind == "attempt").ToList();
        var duplicateAttemptIds = attemptRows
            .GroupBy(x => x.AttemptId, StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => x.Key)
            .ToList();
        if (duplicateAttemptIds.Count > 0)
            throw new InvalidOperationException(
                $"Attempt output contains duplicate attempt_id values: {string.Join(", ", duplicateAttemptIds.Take(5))}.");
        ValidateRows(rows);
        var generatedRows = rows
            .Where(x => x.RowKind == "generated_test" ||
                        x.RowKind == "attempt" &&
                        (x.GeneratedTestMemberId.HasValue || !string.IsNullOrWhiteSpace(x.GeneratedTestMethodName)))
            .GroupBy(x => (x.AttemptId, x.GeneratedTestMemberId, x.GeneratedTestMethodName))
            .Select(x => x.First())
            .ToList();
        var testResultRows = rows.Where(x => x.RowKind == "test_result").ToList();

        await WriteRowsAsync(ResolvePath(experimentRun), attemptRows, "attempt", cancellationToken);
        await WriteRowsAsync(ResolveGeneratedTestsPath(experimentRun), generatedRows, "generated_test", cancellationToken);
        await WriteRowsAsync(ResolveTestResultsPath(experimentRun), testResultRows, "test_result", cancellationToken);
        await WriteManifestAsync(experimentRun, cancellationToken);
    }

    public async Task AppendAsync(
        ExperimentRun experimentRun,
        ExperimentResultFileRow row,
        CancellationToken cancellationToken = default)
    {
        ValidateRows([row]);
        await AppendRowAsync(experimentRun, row, row.RowKind, cancellationToken);
        if (row.RowKind == "attempt" &&
            (row.GeneratedTestMemberId.HasValue || !string.IsNullOrWhiteSpace(row.GeneratedTestMethodName)))
            await AppendRowAsync(experimentRun, row, "generated_test", cancellationToken);
    }

    public async Task JoinAsync(ExperimentRun experimentRun, CancellationToken cancellationToken = default)
    {
        var resultsPath = ResolvePath(experimentRun);
        await using var held = await SharedFile.LockAsync(Path.GetFullPath(resultsPath), cancellationToken);
        var hasRows = _part != null;
        var parts = TakeParts(resultsPath);
        try
        {
            foreach (var rowKind in RowKinds)
                await JoinAsync(PathOf(resultsPath, rowKind), rowKind, parts, cancellationToken);
            if (hasRows || parts.Count > 0 && !File.Exists(ResolveManifestPath(experimentRun)))
                await WriteManifestAsync(experimentRun, cancellationToken);

            foreach (var part in parts) Directory.Delete(part.Folder, true);
            _writtenKeys.Clear();
        }
        finally
        {
            foreach (var part in parts) part.Dispose();
            _part = null;
        }

        var folder = ResolvePartsFolder(resultsPath);
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    /// <summary>Lets go of rows that weren't joined, so that the next run can join them.</summary>
    public void Dispose()
    {
        _part?.Dispose();
        _part = null;
    }

    public static string ResolvePath(ExperimentRun experimentRun)
    {
        return string.IsNullOrWhiteSpace(experimentRun.ResultsFilePath)
            ? Path.Combine(DefaultResultsDirectory, $"experiment-{experimentRun.Id}-results.csv")
            : experimentRun.ResultsFilePath;
    }

    public static string ResolveGeneratedTestsPath(ExperimentRun experimentRun) =>
        AddSuffix(ResolvePath(experimentRun), "generated-tests");

    public static string ResolveTestResultsPath(ExperimentRun experimentRun) =>
        AddSuffix(ResolvePath(experimentRun), "test-results");

    public static string ResolveManifestPath(ExperimentRun experimentRun) =>
        Path.ChangeExtension(ResolvePath(experimentRun), ".manifest.json");

    /// <summary>Where the rows of a repository are until they are joined: a folder for each, beside the results file.</summary>
    public static string ResolvePartsFolder(string resultsPath) => resultsPath + ".parts";

    public static string ResolveResultsFilePath(ExperimentConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.OutputPath))
            return Path.Combine(DefaultResultsDirectory, DefaultResultsFileName);

        var outputPath = config.OutputPath.Trim();
        return Path.GetExtension(outputPath).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? outputPath
            : Path.Combine(outputPath, DefaultResultsFileName);
    }

    /// <summary>
    /// Checks that results can be added to this file. One written by an earlier version has other columns,
    /// and new rows would land in the wrong ones.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has other columns.</exception>
    public static void RequireCurrentColumns(string path)
    {
        var partsFolder = ResolvePartsFolder(path);
        var parts = Directory.Exists(partsFolder)
            ? Directory.EnumerateFiles(partsFolder, "*.csv", SearchOption.AllDirectories)
            : [];
        foreach (var file in RowKinds.Select(x => PathOf(path, x)).Where(File.Exists).Concat(parts))
        {
            var header = File.ReadLines(file).FirstOrDefault();
            if (string.IsNullOrEmpty(header) || header == string.Join(",", Headers)) continue;

            throw new InvalidOperationException(
                $"The results file '{file}' was written by another version of TestMap and has other columns. " +
                "Move it away, or set another ExperimentConfig.OutputPath.");
        }
    }

    private static string FormatRow(ExperimentResultFileRow row, string? rowKindOverride = null)
    {
        return string.Join(
            ",",
            Escape(row.ResultsSchemaVersion),
            Escape(rowKindOverride ?? row.RowKind),
            Escape(row.AttemptId),
            Escape(row.ExperimentRunId.ToString()),
            Escape(row.ExperimentRunUid),
            Escape(row.ExperimentSeriesId),
            Escape(row.CandidateList),
            Escape(row.CandidateListSha256),
            Escape(row.ProducerLane),
            Escape(row.ToolId),
            Escape(row.ToolRunStatus),
            Escape(row.ToolValidationOutcome),
            Escape(row.ToolArtifactPath),
            Escape(row.ToolChangedFilesCount.ToString()),
            Escape(row.ToolProductionFilesChanged.ToString()),
            Escape(row.ToolTestFilesChanged.ToString()),
            Escape(row.ToolProjectFilesChanged.ToString()),
            Escape(row.ToolDeletedFilesCount.ToString()),
            Escape(row.ToolAttemptId?.ToString() ?? string.Empty),
            Escape(row.ToolAttemptTargetedBaselineId?.ToString() ?? string.Empty),
            Escape(row.ToolPostAttemptTestRunId?.ToString() ?? string.Empty),
            Escape(row.RepoUrl),
            Escape(row.RepoOwner),
            Escape(row.RepoName),
            Escape(row.CommitHash),
            Escape(row.TargetId),
            Escape(row.RepositoryIdentity),
            Escape(row.RequestedCommit),
            Escape(row.ResolvedCommit),
            Escape(row.TargetManifestSha256),
            Escape(row.TargetSourceSha256),
            Escape(row.ProvenancePolicyVersion),
            Escape(row.WorkspaceIntegrityStatus),
            Escape(row.RunDate.ToString("O")),
            Escape(row.Task),
            Escape(row.SubjectKind.ToString()),
            Escape(row.SubjectName),
            Escape(row.CoverageGap?.ToString() ?? string.Empty),
            Escape(row.MutationGap?.ToString() ?? string.Empty),
            Escape(row.GapGroup?.ToString() ?? string.Empty),
            Escape(row.TargetSelectionStrategy),
            Escape(row.GenerationApproach.ToString()),
            Escape(FormatNullable(row.SourceMethodMaintainabilityIndex)),
            Escape(FormatNullable(row.SourceMethodCyclomaticComplexity)),
            Escape(FormatNullable(row.SourceMethodClassCoupling)),
            Escape(FormatNullable(row.SourceMethodDepthOfInheritance)),
            Escape(FormatNullable(row.SourceMethodSourceLinesOfCode)),
            Escape(FormatNullable(row.SourceMethodExecutableLinesOfCode)),
            Escape(FormatNullable(row.BaselineTestMaintainabilityIndex)),
            Escape(FormatNullable(row.BaselineTestCyclomaticComplexity)),
            Escape(FormatNullable(row.BaselineTestClassCoupling)),
            Escape(FormatNullable(row.BaselineTestDepthOfInheritance)),
            Escape(FormatNullable(row.BaselineTestSourceLinesOfCode)),
            Escape(FormatNullable(row.BaselineTestExecutableLinesOfCode)),
            Escape(FormatNullable(row.GeneratedTestMaintainabilityIndex)),
            Escape(FormatNullable(row.GeneratedTestCyclomaticComplexity)),
            Escape(FormatNullable(row.GeneratedTestClassCoupling)),
            Escape(FormatNullable(row.GeneratedTestDepthOfInheritance)),
            Escape(FormatNullable(row.GeneratedTestSourceLinesOfCode)),
            Escape(FormatNullable(row.GeneratedTestExecutableLinesOfCode)),
            Escape(row.BaselineTestSmells),
            Escape(row.GeneratedTestSmells),
            Escape(row.Provider.ToString()),
            Escape(row.Model),
            Escape(row.ContextMode.ToString()),
            Escape(row.BudgetMode.ToString()),
            Escape(row.AblationVariantId),
            Escape(row.StepsIncluded),
            Escape(row.SourceMemberVisibility),
            Escape(row.AccessStrategy),
            Escape(row.AccessPathMemberIds),
            Escape(row.TestMappingCount.ToString()),
            Escape(row.SetupBindingCount.ToString()),
            Escape(row.AttemptNumber.ToString()),
            Escape(row.RepairAttemptNumber?.ToString() ?? string.Empty),
            Escape(row.SourceMemberId.ToString()),
            Escape(row.SourceMethodName),
            Escape(row.SourceMethodSignature),
            Escape(FormatNullable(row.SourceMethodBaselineCoverage)),
            Escape(row.SourceMethodComplexity.ToString("R")),
            Escape(row.BaselineTestState),
            Escape(row.BaselineTestMethod),
            Escape(row.GeneratedTestMethodName),
            Escape(row.GeneratedTestCompiled.ToString()),
            Escape(row.GeneratedTestExecuted.ToString()),
            Escape(row.GeneratedTestPassed.ToString()),
            Escape(FormatNullable(row.CoverageBefore)),
            Escape(FormatNullable(row.CoverageAfter)),
            Escape(FormatNullable(row.CoverageDelta)),
            Escape(row.MutationScoreBefore?.ToString("R") ?? string.Empty),
            Escape(row.MutationScoreAfter?.ToString("R") ?? string.Empty),
            Escape(row.MutationScoreDelta?.ToString("R") ?? string.Empty),
            Escape(row.MutantKilled?.ToString() ?? string.Empty),
            Escape(row.OutcomeClassification),
            Escape(row.TaskSucceeded.ToString()),
            Escape(row.TaskChecks),
            Escape(row.ValidatedSuccess.ToString()),
            Escape(row.ValidatedEvidencePositive.ToString()),
            Escape(row.ValidatedLowImpact.ToString()),
            Escape(row.ImpactEvaluable.ToString()),
            Escape(row.MetricImproved.ToString()),
            Escape(row.PositiveImpact?.ToString() ?? string.Empty),
            Escape(row.ProducedChange.ToString()),
            Escape(row.CoverageMeasurementStatus),
            Escape(row.MutationMeasurementStatus),
            Escape(row.ImpactMeasurementStatus),
            Escape(row.ImpactAttribution),
            Escape(row.MeasurementPolicyVersion),
            Escape(FormatNullable(row.AssertionCount)),
            Escape(row.AssertionStrength?.ToString() ?? string.Empty),
            Escape(row.AssertionKinds ?? string.Empty),
            Escape(row.AssertionBasis?.ToString() ?? string.Empty),
            Escape(row.AssertionCount.HasValue ? AssertionCounts.RulesVersion : string.Empty),
            Escape(row.ToolObservedOutcome),
            Escape(row.FailureKind),
            Escape(row.FailureStage),
            Escape(row.FailureCategory),
            Escape(row.FailureSummary),
            Escape(row.RoslynValidationSucceeded.ToString()),
            Escape(row.RoslynValidationSkipped.ToString()),
            Escape(row.RoslynDiagnosticsBeforeCount.ToString()),
            Escape(row.RoslynDiagnosticsAfterCount.ToString()),
            Escape(row.NewRoslynDiagnosticsCount.ToString()),
            Escape(row.NewRoslynDiagnostics),
            Escape(row.UsageAvailable.ToString()),
            Escape(row.UsageStatus),
            Escape(row.UsageSource),
            Escape(row.UsagePolicyVersion),
            Escape(FormatNullable(row.InputTokens)),
            Escape(FormatNullable(row.OutputTokens)),
            Escape(FormatNullable(row.EstimatedPromptTokens)),
            Escape(FormatNullable(row.TotalTokens)),
            Escape(FormatNullable(row.CumulativeInputTokens)),
            Escape(FormatNullable(row.CumulativeOutputTokens)),
            Escape(FormatNullable(row.CumulativeTokens)),
            Escape(row.GenerationDurationSeconds.ToString("R")),
            Escape(row.ValidationDurationSeconds.ToString("R")),
            Escape(row.TotalAttemptDurationSeconds.ToString("R")),
            Escape(FormatNullable(row.BaselineTestExecutionTimeMs)),
            Escape(FormatNullable(row.GeneratedTestExecutionTimeMs)),
            Escape(row.PromptVersion),
            Escape(row.GenerationAttemptId.ToString()),
            Escape(row.TestExecutionId?.ToString() ?? string.Empty),
            Escape(row.GeneratedTestMemberId?.ToString() ?? string.Empty),
            Escape(row.TestResultId?.ToString() ?? string.Empty),
            Escape(row.ResumeStableKey));
    }

    private static async Task WriteRowsAsync(
        string path,
        IReadOnlyCollection<ExperimentResultFileRow> rows,
        string rowKind,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",", Headers));
        foreach (var row in rows) builder.AppendLine(FormatRow(row, rowKind));
        await File.WriteAllTextAsync(path, builder.ToString(), cancellationToken);
    }

    private async Task AppendRowAsync(
        ExperimentRun experimentRun,
        ExperimentResultFileRow row,
        string rowKind,
        CancellationToken cancellationToken)
    {
        var key = rowKind + "|" + BuildRowKey(
            rowKind,
            row.AttemptId,
            row.GeneratedTestMemberId?.ToString() ?? string.Empty,
            row.GeneratedTestMethodName,
            row.TestResultId?.ToString() ?? string.Empty);
        if (!_writtenKeys.Add(key)) return;

        try
        {
            _part ??= await Part.StartAsync(ResolvePath(experimentRun), experimentRun, cancellationToken);
            await using var stream = new FileStream(
                PathOf(_part.ResultsPath, rowKind), FileMode.Append, FileAccess.Write, FileShare.Read);
            var text = FormatRow(row, rowKind) + Environment.NewLine;
            if (stream.Length == 0) text = HeaderLine + text;
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken);
        }
        catch
        {
            _writtenKeys.Remove(key);
            throw;
        }
    }

    /// <summary>
    /// The rows of this repository, and those that stopped runs left behind. A part that another run still writes to is that
    /// run's to join.
    /// </summary>
    private List<Part> TakeParts(string resultsPath)
    {
        var parts = new List<Part>();
        var folder = ResolvePartsFolder(resultsPath);
        if (!Directory.Exists(folder)) return parts;

        foreach (var partFolder in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            var part = partFolder == _part?.Folder ? _part : Part.TryTake(partFolder, resultsPath);
            if (part != null) parts.Add(part);
        }

        return parts;
    }

    private static async Task JoinAsync(
        string path, string rowKind, IReadOnlyList<Part> parts, CancellationToken cancellationToken)
    {
        var added = new List<string>();
        foreach (var part in parts)
            added.AddRange((await ReadRecordsAsync(PathOf(part.ResultsPath, rowKind), cancellationToken)).Skip(1));
        if (added.Count == 0) return;

        var records = await ReadRecordsAsync(path, cancellationToken);
        if (records.Count == 0) records.Add(HeaderLine);
        var keys = records.Skip(1).Select(x => BuildRowKey(rowKind, x)).ToHashSet(StringComparer.Ordinal);
        records.AddRange(added.Where(x => keys.Add(BuildRowKey(rowKind, x))));

        await SharedFile.PublishAsync(
            path, Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Concat(records))).ToArray(), cancellationToken);
    }

    /// <exception cref="InvalidOperationException">The file has other columns.</exception>
    private static async Task<List<string>> ReadRecordsAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return [];
        var text = Encoding.UTF8.GetString(await SharedFile.ReadAsync(path, cancellationToken)).TrimStart('\uFEFF');
        var records = CsvRecords.Split(text).ToList();
        if (records.Count > 0 && records[0].TrimEnd('\r', '\n') != string.Join(",", Headers))
            throw new InvalidOperationException($"The results file '{path}' has other columns than this version of TestMap writes.");
        return records;
    }

    private static string BuildRowKey(string rowKind, string record)
    {
        var fields = CsvRecords.Fields(record);

        string Get(string name)
        {
            var index = Array.IndexOf(Headers, name);
            return index < fields.Count ? fields[index] : string.Empty;
        }

        return BuildRowKey(
            rowKind,
            Get("attempt_id"),
            Get("generated_test_member_id"),
            Get("generated_test_method_name"),
            Get("test_result_id"));
    }

    private static string BuildRowKey(
        string rowKind,
        string attemptId,
        string generatedTestMemberId,
        string generatedTestMethodName,
        string testResultId)
    {
        return rowKind switch
        {
            "attempt" => attemptId,
            "generated_test" => $"{attemptId}|{generatedTestMemberId}|{generatedTestMethodName}",
            "test_result" => $"{attemptId}|{testResultId}|{generatedTestMemberId}|{generatedTestMethodName}",
            _ => throw new InvalidOperationException($"Unknown result row_kind '{rowKind}'.")
        };
    }

    private static async Task WriteManifestAsync(
        ExperimentRun experimentRun,
        CancellationToken cancellationToken)
    {
        var manifest = new
        {
            results_schema_version = ExperimentResultFileRow.CurrentSchemaVersion,
            experiment_run_uid = experimentRun.RunUid,
            experiment_series_id = experimentRun.ExperimentSeriesId,
            attempt_file = ResolvePath(experimentRun),
            generated_test_file = ResolveGeneratedTestsPath(experimentRun),
            test_result_file = ResolveTestResultsPath(experimentRun),
            coverage_unit = "fraction",
            mutation_score_unit = "percentage_points",
            coverage_noise_floor = EvaluationImpactPolicy.CoverageNoiseFloor,
            mutation_noise_floor = EvaluationImpactPolicy.MutationNoiseFloor,
            measurement_policy_version = EvaluationImpactPolicy.Version
            ,rules_version = experimentRun.RulesVersion
            ,assertion_strength_rules = AssertionCounts.RulesVersion
            ,target_id = experimentRun.TargetId
            ,repository_identity = experimentRun.RepositoryIdentity
            ,requested_commit = experimentRun.RequestedCommit
            ,resolved_commit = experimentRun.ResolvedCommit
            ,target_manifest_sha256 = experimentRun.TargetManifestSha256
            ,target_source_sha256 = experimentRun.TargetSourceSha256
            ,provenance_policy_version = experimentRun.ProvenancePolicyVersion
            ,workspace_integrity_status = experimentRun.WorkspaceIntegrityStatus
        };
        await SharedFile.PublishAsync(
            Path.GetFullPath(ResolveManifestPath(experimentRun)),
            JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);
    }

    private static string HeaderLine => string.Join(",", Headers) + Environment.NewLine;

    private static string PathOf(string resultsPath, string rowKind)
    {
        return rowKind switch
        {
            "generated_test" => AddSuffix(resultsPath, "generated-tests"),
            "test_result" => AddSuffix(resultsPath, "test-results"),
            _ => resultsPath
        };
    }

    private static string AddSuffix(string path, string suffix)
    {
        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        return Path.Combine(directory, $"{fileName}-{suffix}{extension}");
    }

    private static void ValidateRows(IEnumerable<ExperimentResultFileRow> rows)
    {
        foreach (var row in rows)
        {
            if (row.RowKind is not ("attempt" or "generated_test" or "test_result"))
                throw new InvalidOperationException($"Unknown result row_kind '{row.RowKind}'.");
            if (string.IsNullOrWhiteSpace(row.AttemptId))
                throw new InvalidOperationException("Every result row requires a canonical attempt_id.");
            if (string.IsNullOrWhiteSpace(row.ExperimentRunUid))
                throw new InvalidOperationException("Every result row requires experiment_run_uid.");
            if (row.ResultsSchemaVersion != ExperimentResultFileRow.CurrentSchemaVersion)
                throw new InvalidOperationException(
                    $"Pinned evaluation output requires results schema version {ExperimentResultFileRow.CurrentSchemaVersion}.");
            if (string.IsNullOrWhiteSpace(row.TargetId) ||
                string.IsNullOrWhiteSpace(row.RepositoryIdentity) ||
                string.IsNullOrWhiteSpace(row.TargetManifestSha256) ||
                string.IsNullOrWhiteSpace(row.TargetSourceSha256) ||
                string.IsNullOrWhiteSpace(row.ProvenancePolicyVersion))
                throw new InvalidOperationException("Result rows require complete target provenance.");
            if (row.RequestedCommit.Length != 40 || row.ResolvedCommit.Length != 40 ||
                !string.Equals(row.RequestedCommit, row.ResolvedCommit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Result rows require equal full requested and resolved commits.");
            if (!string.Equals(row.CommitHash, row.ResolvedCommit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("commit_hash must equal resolved_commit.");
            if (!Enum.TryParse<WorkspaceIntegrityStatus>(row.WorkspaceIntegrityStatus, true, out var integrity))
                throw new InvalidOperationException("Result rows require a recognized workspace integrity status.");
            if ((row.ValidatedSuccess || row.PositiveImpact == true) && !integrity.IsVerified())
                throw new InvalidOperationException("Validated success and positive impact require verified workspace integrity.");
        }
    }

    private static string FormatNullable(int? value)
    {
        return value?.ToString() ?? string.Empty;
    }

    private static string FormatNullable(double? value)
    {
        return value?.ToString("R") ?? string.Empty;
    }

    private static string Escape(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    /// <summary>The files with the rows of one repository. Nobody else joins them while this run has them.</summary>
    private sealed class Part(string folder, string resultsFileName, FileStream hold) : IDisposable
    {
        public string Folder { get; } = folder;
        public string ResultsPath { get; } = Path.Combine(folder, resultsFileName);

        public static async Task<Part> StartAsync(
            string resultsPath, ExperimentRun run, CancellationToken cancellationToken)
        {
            // Another run that joins right now would take the new folder for one that was left behind.
            await using var held = await SharedFile.LockAsync(Path.GetFullPath(resultsPath), cancellationToken);
            var name = string.Create(
                CultureInfo.InvariantCulture,
                $"{run.StartedAt:yyyyMMdd-HHmmss}-{run.RepositoryIdentity}-{run.RunUid[..Math.Min(8, run.RunUid.Length)]}");
            var folder = Path.Combine(
                ResolvePartsFolder(resultsPath),
                string.Concat(name.Select(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '.' ? x : '-')));
            Directory.CreateDirectory(folder);
            return TryTake(folder, resultsPath) ??
                   throw new IOException($"The folder '{folder}' for the results of this run can't be used.");
        }

        public static Part? TryTake(string folder, string resultsPath)
        {
            var hold = SharedFile.TryHold(folder + ".lock");
            return hold == null ? null : new Part(folder, Path.GetFileName(resultsPath), hold);
        }

        public void Dispose()
        {
            hold.Dispose();
        }
    }
}
