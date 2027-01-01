# TestMap Analysis

Post-run analysis of TestMap test-generation evaluations. Builds clean CSVs from experiment
outputs, then explores them in notebooks — comparing the **LLM lane** against the **agentic-tool
lane**.

## Prerequisites

- Python 3.13+ with [uv](https://docs.astral.sh/uv/) — run `uv sync` once to install deps.
- Source data from a TestMap run:
  - experiment **result CSV(s)** (e.g. `combined-llm-vs-tools-experiment-results.csv`), and
  - per-repo **`analysis.db`** SQLite files — typically under `TestMap/Output/`.

The `--db` files are optional but required for assertion counts, before/after diffs, and
mutation-operator survival (see [docs/data_reference.md](docs/data_reference.md)).

**A folder that `testmap export tables` wrote can stand for both,** and is the better source for a study of version 4. It has
everything in one place, and its tables stay the same when a database changes
([what is in it](../Docs/reference/tables.md)):

```powershell
uv run python -m analysis build-datasets --results <folder> --db <folder> --out data
```

Every command that takes `--results` or `--db` takes such a folder. One with a version that this analysis doesn't know is
refused.

## Quickstart

```powershell
# 1. Build the canonical datasets into data/
uv run python -m analysis build-datasets `
  --results "../TestMap/Output/combined-llm-vs-tools-experiment-results.csv" `
  --db "../TestMap/Output/**/analysis.db" --out data

# 2. Export the qualitative failure set (Markdown case files for open coding)
uv run python -m analysis export-failures `
  --results "../TestMap/Output/combined-llm-vs-tools-experiment-results.csv" `
  --db "../TestMap/Output/**/analysis.db" --out data/failures --markdown

# 3. Explore — notebooks read only from data/
uv run jupyter lab notebooks
```

Point `--results` at your run's result CSV (repeat the flag or glob for several); repeat `--db`
per repository database.

## Commands

| Command | Purpose |
|---|---|
| `build-datasets` | Build the canonical CSVs + overview from result CSVs (and DBs). |
| `export-failures` | Build the failure dataset. `--markdown` writes per-case files; `--sample {all,stratified-lane,stratified-label,stratified-tool,top-n,high-severity,first-attempt,lane-llm,lane-agentic}` filters (`--seed` fixes stratified draws). Infrastructure failures are excluded unless `--include-infrastructure`. Artifact paths are re-rooted under each database's folder; pass `--logs <run>/logs` to re-root run logs. |
| `overview` | Headline counts (JSON/CSV) from an attempts CSV. |
| `audit` | Data-completeness report to run before analysis. |
| `export-training` | ML training export. `--grain {mapping,candidate,pair}`. |
| `repo-report` | Render a single-repository report. |
| `msr-population` | Select the MSR validation population from execution + validation reports; copy the corpus. |
| `build-msr-datasets` | Consolidate per-repo `analysis.db` files into MSR validation frames + structural checks. |
| `msr-coverage-audit` | Find repos claiming coverage with no coverage rows; classify why, write exclusions. |
| `msr-validate` | Draw the seeded human-judged sample; write units, codebooks, and rater forms. |
| `msr-collect` | Parse filled rating forms; report inter-rater agreement and agreement with TestMap. |
| `candidate-paths` | Per eligible candidate: access-path hops from its paired test, setup bindings, and whether the default selector picks it (`--per-repo`). Input for `R/power_glmm.R --predictor=path_hops_capped`. |

## Outputs (`data/`)

| File | Grain / contents |
|---|---|
| `evaluation_attempts.csv` | one row per attempt (LLM generation attempt or agentic tool attempt) |
| `evaluation_candidates.csv` | best attempt per (candidate, lane) |
| `evaluation_repositories.csv` | one row per (repository revision, lane) |
| `evaluation_repository_families.csv` | one row per (repository family, lane), aggregating revisions explicitly |
| `generated_tests.csv` | one row per generated/linked test |
| `tool_generated_test_links.csv` | agentic tool attempt → generated test member links |
| `mutation_operators.csv` | mutation-operator survival profile per repo (needs `--db`) |
| `evaluation_overview.json` / `.csv` | headline totals and outcome counts |
| `failures/failure_cases.csv` / `.jsonl` | qualitative failure dataset |
| `failures/cases/` | per-case Markdown (with `--markdown`) |

## Notebooks (`notebooks/`)

| Notebook | Focus |
|---|---|
| `00_msr_validation` | Mining-layer validation: availability, distributions, IQRs, structural checks. |
| `00b_pilot_msr_validation` | The same checks on the pilot's post-experiment databases. |

Exploratory notebooks live in `notebooks/exploratory/`; point them at a dataset with
`ANALYSIS_DATA_DIR` (default `../../data`).

| Notebook | Focus |
|---|---|
| `exploratory/01_repository_evaluation` | One repository (run per repo by `repo-report`); same sections as 02. |
| `exploratory/02_cross_repo_overview` | All repositories: outcomes (including how each lane fails), metric movement, generated tests, smells, assertions, mutation profile, footprint, cost, completeness. |
| `exploratory/03_cross_repo_lane_comparison` | LLM vs agentic: headline pass@1 pairs, chain/attempt/repository-weighted rates, cost-effectiveness, cost per validated test. |
| `exploratory/04_model_tool_analysis` | Per model/tool: rates with Wilson CIs, tool family x backbone interaction, producer summary and cost frontier, robustness, smells, predictors, repair. |
| `exploratory/05_failure_casebook` | Failure cases for qualitative coding: labels, seeded sample, headline-pair disagreements, safety failures. |

## R: GLMM power analysis (`R/`)

The data pipeline is Python; the GLMMs (complexity, path length) and their simulation-based power analysis use R
(lme4, simr), the reference implementations. Requires R ≥ 4.4 (`Rscript R/install.R` once).
Run from `Analysis/`:

```powershell
# 1. Candidate export (paths, setup, structural metrics, default-selection replay), then
#    pilot-derived inputs: base rate, lane effect and config SD per outcome (null GLMM on the
#    pilot chains); the complexity_index transform frozen on the MSR method corpus and
#    applied to the MSR experiment candidates to form the simulation pool.
uv run python -m analysis candidate-paths --db "<MSR>/Output/*/*/*/analysis.db" --out R/output/msr_candidate_paths.csv
Rscript R/pilot_parameters.R            # -> pilot_parameters.json, complexity_transform.json, complexity_pool.csv

# 2. Power grid (resumable: finished cells are cached in R/output/power/cells/)
Rscript R/power_glmm.R --nsim=20                               # smoke test
Rscript R/power_glmm.R --fast=TRUE --nsim=200                  # explore a grid (nAGQ = 0)
Rscript R/power_glmm.R                                         # confirmatory: Laplace, 1000 sims
Rscript R/power_glmm.R --help                                  # all grid options

# Path length instead of complexity (OR per hop from the paired test to the candidate)
Rscript R/power_glmm.R --predictor=path_hops_capped --pool=R/output/msr_candidate_paths.csv `
  --pool-filter=selected_default --out=R/output/power_path   # drop the filter for randomized cohorts

# 3. RQ1 exact McNemar power over discordance q and paired difference delta
Rscript R/power_mcnemar.R --q=0.12,0.2,0.34 --delta=0.07,0.1 --n=408 --alpha=0.1
```

| Script | Purpose |
|---|---|
| `common.R` | Shared model formula; `complexity_index` transform (log1p, z-score, sign-align, PC1 anchored to SLOC) fitted once and applied frozen; CLI parsing. |
| `pilot_parameters.R` | Pilot → simulation inputs. The pilot has one candidate per repo, so its candidate SD is repo + candidate combined and barely identified; it centres the `--sd-candidate` grid. |
| `power_mcnemar.R` | Exact power and required n for the paired lane comparison, by discordance and paired difference. |
| `power_glmm.R` | `simr::makeGlmer` + `powerSim` for one candidate-level predictor (`--predictor`, default `complexity_index`) over a grid of effect sizes, design sizes and variance components. OR = 1 cells are the type I error check. |

The GLMM unit is the chain (candidate × config, where config = lane/producer/budget arm), not
the repair step. Outcomes: `success` = any validated success in the chain; `vep` = any
`ValidatedEvidencePositive` attempt.

## Key semantics

- Two lanes: `llm` and `agentic`, both canonicalized to one row per attempt; generated tests are
  loaded from the separate result child file.
- `validated_success` = `ValidatedEvidencePositive` **or** `ValidatedLowImpact`; `positive_impact`
  (VEP) = test passed **and** metrics improved ≥ noise floor (coverage ≥ 1pp or mutation ≥ 1pp).
- `effective_tokens` = lane-fair cost (LLM cumulative repair-chain total; agentic total run) — use
  it, not raw `total_tokens`, for cost comparisons.
- Independent runs/work items remain separate chains. Repair costs follow numeric attempt order.
  VEP cost comparisons select successful VEP chains and pool both LLM arms; missing usage stays missing.
- Candidate-weighted views are the primary headline; attempt-weighted is a sensitivity check.
- `read_result_grains()` reads results schema 5.4 only. A file of TestMap version 3 (schema 3.0 or 4.0) is refused:
  analyze it with version 3, for the evaluation of January 2027 with the tag `eval-jan10`.
- `assertion_count` and `assertion_strength` say how many checks a test makes and of what kind, `W1` to `S3`. They
  don't say that the checks are right or that they kill mutants, so read them beside the mutation score.
  The rules are in [Docs/ASSERTIONS.md](../Docs/ASSERTIONS.md).
- Run the audit before you publish results about assertions. It reports counts without a label, labels made with
  other rules, and attempts whose count isn't the sum of their tests.

Column dictionary and lane-specific details: [docs/data_reference.md](docs/data_reference.md).

Training mapping exports preserve mapping grain and use explicitly identified initial measurement reports. Rebuild
exports to obtain the new provenance columns and missingness behavior.
