# Data Reference

Column and semantics reference for the datasets in `data/`. For the operational quickstart see
[../README.md](../README.md). The tables that the datasets can be built from are on
[a page of their own](../../Docs/reference/tables.md).

## Lanes and grain

- `lane`: `llm` (direct LLM generation) or `agentic` (external tool).
- Result schema 5.5 writes separate attempt, generated-test, and test-result CSVs with pinned target,
  revision, manifest, and workspace-integrity provenance. Agentic attempts
  remain one row at attempt grain even when one tool invocation creates several tests.
- `attempt_id` is a deterministic SHA-256 key over repository, experiment series/run, lane, stable
  work-item key, and attempt number. Local `generation_attempt_id` and `tool_attempt_id` values are
  retained for database joins but are not globally unique.
- `task` — what was asked for, such as `add-tests` ([the tasks](../../Docs/reference/rules.md#tasks)). `subject_kind` is
  what it works on: `Method`, `Test`, `TestGroup` or `Bug`, and `subject_name` the name of a test, a group or a bug, and empty for
  a method. Rows of two tasks answer two questions, so don't pool them.
- `coverage_gap` and `mutation_gap` — what the method's own tests left open when it was chosen
  ([the rule](../../Docs/reference/rules.md#gap)). Empty means that it wasn't measured. `gap_group` (`Coverage` or
  `Mutation`) counts each method once: one with both gaps is in `Coverage`. Split by `gap_group` to compare the two groups of
  a study, and by both columns to see the methods with both gaps. When the numbers of a study differ between the groups,
  a pooled mean leans to the larger one.
- `candidate_key` = `repository_identity|resolved_commit|target_id|source_member_id`, and `|subject_name` for a task
  that doesn't work on a method: two tests can be measured with one method (lane-independent). `repository_key` = `repository_identity|resolved_commit`, where
  `repository_identity` is the canonical `owner/repo`.
- Chains group by candidate, lane, producer, budget arm, and available run/work-item identity:
  `experiment_run_uid` (legacy fallback `experiment_run_id`) and `resume_stable_key`
  (fallback `matrix_work_item_key`). Independent repetitions remain separate. Pairing requires
  explicitly selecting one run/configuration per candidate and lane when repetitions exist.

## Outcome columns

- `outcome_classification` — authoritative label: `ValidatedEvidencePositive` (VEP),
  `ValidatedLowImpact` (VLI), `ValidatedImpactUnknown`, `FailedEvidencePositive`, `ValidationFailed`, `BuildFailed`,
  `TestsFailed`, `TimedOut`, `ToolFailed`, `ConstraintViolation`, `NoChange`, `NotEvaluated`.
  [Rules](../../Docs/reference/rules.md#outcome) says how the validated ones are chosen. The manifest beside the results
  names the version of the rules in `rules_version`.
- `task_succeeded` — whether the attempt did what its task asks for. It is true for VEP and no other label.
- `validated_success` — VEP, VLI, or `ValidatedImpactUnknown` (validation passed).
- `validated_evidence_positive` / `positive_impact` — VEP only (passed **and** metrics improved
  above the noise floor). This is the primary practical-impact measure.
- `metric_improved` — `coverage_delta` ≥ 0.01 (1pp on the 0–1 scale) **or** `mutation_score_delta`
  ≥ 1.0 (1pp on the 0–100 scale).
- `ValidatedImpactUnknown` means validation passed but no comparable before/after metric was
  available. `positive_impact` remains missing for these attempts rather than becoming false.
- `produced_change` — the attempt applied a change (LLM: a test was written; agentic:
  `changed_files_count > 0`).

## Metrics

- Coverage stored as a 0–1 fraction; mutation score as 0–100.
- **Shared baseline.** Each candidate is measured once (a targeted coverage + mutation run)
  before either lane, recorded in `candidate_baselines`, and both lanes compare against it:
  LLM `baseline_test_run_id` and agentic `targeted_baseline_id` are the same run, so `*_before`
  is identical across every arm and tool of a candidate. A resumed run reuses the stored
  baseline. A candidate whose baseline is unusable is skipped in both lanes, with the reason
  in `candidate_baselines.failure_reason`. The audit's `candidate_baseline_mismatch` error
  flags any candidate compared against more than one baseline. Databases without
  `candidate_baselines` (pilots V1–V3) measured a baseline per LLM attempt; the audit reports
  those as `legacy_per_attempt_baselines` (info).
- `*_before` / `*_after` / `*_delta` for coverage and mutation. When a build/test failure prevents a
  post-measurement, `*_after`/`*_delta` are set to `NaN` (not 0) so they drop out of distributions.
- `effective_tokens` — lane-fair token cost. **Attempt level**: agentic `total_tokens`; LLM
  `cumulative_tokens` (repair-chain running total). **Chain level**: LLM last non-null cumulative
  total in numeric attempt order, agentic sum. Duplicate or partially missing sequence numbers
  are rejected; multi-step cumulative costs require a sequence. Input/output components follow
  the same order. Do **not** sum attempt-level LLM cumulative totals.
- For tokens among VEP results, filter chains to `any_positive_impact == True`, then summarize
  their measured `effective_tokens`. Pool both LLM budget arms for the all-LLM comparison.
  Missing agentic usage remains missing; report the number of VEP chains with measured usage.
- Change footprint (agentic): `changed_files_count`, `production_files_changed`,
  `test_files_changed`, `project_files_changed`, `deleted_files_count`. A non-zero production-file
  rate is a correctness risk.

## Assertions

From the result file, for attempts and for generated tests. [Docs/ASSERTIONS.md](../../Docs/ASSERTIONS.md) has the
rules, and [Measurements](../../Docs/components/measurements.md#assertions) says what to mind in a comparison.

| Column | Meaning |
|---|---|
| `assertion_count` | All assertions of the test, or of all tests of the attempt. Empty when there was no test to read, never zero. |
| `assertion_strength` | `W1` to `W5` for weak checks, `S1` to `S3` for strong ones, `Unknown` when the test checks something of a kind TestMap doesn't know. |
| `assertion_kinds` | How many check what, such as `value=2;error=1`. `always_true` counts assertions that can't fail; the label ignores them. |
| `assertion_basis` | `Project` when the test was read as part of its project, `Text` when it was read from its code alone, because it was never applied or didn't compile. |
| `assertion_strength_rules` | Version of the rules, `strength-1`. |

The labels of the repository's own tests are only in the database: `test_assertion_strengths`, joined to `members`
by `member_id`.

## DB-derived columns (require `--db` at build time)

| Column(s) | Meaning |
|---|---|
| `lines_closed`, `mutants_newly_killed` | Before/after set differences vs the targeted source member: coverage-gap lines closed, and mutants that survived the baseline but were killed after. Tool lane uses `targeted_baseline_id` + `post_attempt_test_run_id`; LLM lane uses `baseline_test_run_id` + `test_run_id`. Gap differences require explicitly usable member and report coverage on both sides; an absent gap row alone is not evidence of coverage. In a version 4 database, a mutant is the same one when its place in the method and its change are, and a line when its distance from the method's first line is. Version 3 has only Stryker's numbers and the lines of the file, which match as long as the attempt changed no production code. Both are `NaN` when the attempt changed the target method itself. |
| `method_mutation_score_before`, `method_mutation_score_after`, `method_mutation_score_delta`, `method_mutants_before`, `method_mutants_after` | Mutation score of the targeted source member only, in percentage points: detected (Killed, Timeout) / valid (detected + Survived + NoCoverage) over that member's non-static mutants in each run; same run pairs as above. `method_mutants_*` is the valid-mutant denominator. All are `NaN` when a run did not mutate the member; the score is `NaN` when the member has no valid mutants. When the attempt changed the member, the values after are those of its new version. Unlike `mutation_score_*` (whole source project), this changes visibly when one test kills a few mutants. |
| `mutation_operators.csv` | Per repository revision × baseline report × mutator: status counts and `survival_rate` = Survived / (Survived + Killed). Includes `repository_key`, owner, commit, `mutation_testing_report_id`, and `_source_db`; profiles are restricted to the evaluation cohort. |

A repository's own flaky tests aren't in any of these files, nor in the database.
[Measurements](../../Docs/components/measurements.md#flaky-tests) says where they are.

Without the database of a run, or without the two measurements, the diffs stay `NaN`.
[Database](../../Docs/reference/database.md) lists the tables they come from.

## Candidate-level additions (`evaluation_candidates.csv`)

`attempt_count`, `any_validated_success`, `any_positive_impact`,
`validated_evidence_positive_count`, `validated_low_impact_count`, `best_coverage_delta`,
`best_mutation_delta`, `total_generated_tests`, `effective_tokens` (lane-fair candidate cost).

`any_positive_impact` uses three-valued logic over evaluable attempts: any true makes the chain
true; all measured false makes it false; otherwise it remains unknown. Infrastructure attempts
are excluded from outcome aggregation.

## Training mapping snapshot

`export-training --grain mapping` retains one row per `mapping_id`. Measurement policy
`initial-test-run-v1` selects the first persisted test run (lowest ID) per project, then its
first coverage report and first solution-baseline mutation report. It does not substitute a
later or targeted report when the initial measurement is unavailable. Report IDs and test-run
IDs are exported. Legacy databases without run provenance use only an unambiguous single
snapshot (`legacy-single-snapshot`); rows that cannot be tied to a selected report stay unknown.

Coverage, gap counts, and mutation features come from these selected reports. Identical
duplicate member-coverage observations are collapsed; conflicting values become missing with
`coverage_observation_status = ConflictingObservations`. Other statuses are `Measured` and
`Unavailable`. Missing or unusable coverage does not produce a zero gap count. Static joins
that duplicate a mapping are rejected rather than expanding the training population.

`source_test_mappings` holds both baseline and attempt-time mappings, updated in place by
`(source_member_id, test_member_id)`, so mapping IDs are stable. `link_kind` says how a link was found: `Direct`,
`Helper` (through code of the tests) or `Possible` (the call can also go to another method). `stryker_agrees` is true
when the test ran a mutant of the method in the repository's baseline, false when it ran none, and empty when the report
doesn't say. `mutants_reached` is the part of the method's mutants that it ran. A database of version 3 keeps its own
names in `link_kind`, such as `DirectMethodInvocation`, and has the other two empty. Its `is_grounded` and `confidence`
aren't exported anymore. Links with another `resolver_version` don't compare: version 3 linked a call through an
interface to every class that implements it.
Baseline mappings are the rows whose test member has `members.origin_kind = 'Baseline'`; the
training export and the MSR mapping frame keep only those. An attempt's mappings are reached
through `attempt_tests.source_test_mapping_id` (`tool_attempt_generated_tests.mapping_id` in version 3) or the LLM row's
`generated_test_member_id` joined to `test_member_id`. Each attempt has its own member rows
(`origin_attempt_id`), also for a test of the same name in the same file. `generated_test_smells`
and the metrics of a generated test are those of that row. They are empty when the test never
became part of its project, and `None` means that it was looked at and has no smell.

## Empty datasets and rebuilds

Header-only result grains are valid. Nonempty rows still require the correct schema version. A
successful rebuild overwrites or removes each optional evaluation output so an older cohort's
generated tests, profiles, or families cannot remain in that output directory. MSR appends validate
and align columns; legacy trace metadata stays nullable within the same CSV schema.
