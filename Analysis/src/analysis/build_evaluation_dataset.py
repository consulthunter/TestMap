"""Build normalized evaluation datasets from result CSVs and optional SQLite databases.

Outputs written to --out:
  evaluation_attempts.csv       one row per attempt
  evaluation_candidates.csv     best attempt per candidate per lane
  evaluation_repositories.csv   one row per repository/lane slice
  generated_tests.csv           one row per generated/linked test
  evaluation_overview.json      headline counts
  evaluation_overview.csv       flattened overview
"""

from __future__ import annotations

import json
from pathlib import Path

import pandas as pd

from analysis.files import (
    ensure_output_dir,
    read_result_grains,
)
from analysis.normalize import (
    build_candidate_summary,
    build_generated_tests_dataset,
    build_repository_summary,
    build_repository_family_summary,
    normalize_attempts,
)
from analysis.summaries import build_overview


def load_raw_attempts(
    results: list[str] | tuple[str, ...],
    db_paths: list[str] | tuple[str, ...],
) -> pd.DataFrame:
    """Load and concatenate attempt rows from result CSVs.

    SQLite join queries are deferred to a future pass when the column
    mapping between CSVs and the DB schema is finalized.
    """
    df, _, _ = read_result_grains(list(results))
    if df.empty:
        print("[warn] No result CSVs found.")
    return df


def build_attempts_dataset(
    raw_df: pd.DataFrame,
    generated_test_df: pd.DataFrame | None = None,
) -> pd.DataFrame:
    """Normalize raw attempt rows into the shared attempt-level schema."""
    if raw_df.empty:
        return pd.DataFrame()
    attempts = normalize_attempts(raw_df)
    if generated_test_df is None or generated_test_df.empty:
        attempts["generated_test_count"] = 0
        return attempts

    if "attempt_id" not in generated_test_df.columns:
        raise ValueError("Generated-test rows require attempt_id for parent aggregation.")
    counts = generated_test_df.groupby("attempt_id").size().rename("generated_test_count")
    attempts = attempts.drop(columns=["generated_test_count"], errors="ignore")
    attempts = attempts.merge(counts, on="attempt_id", how="left").assign(
        generated_test_count=lambda x: x["generated_test_count"].fillna(0).astype("Int64")
    )
    return roll_up_generated_tests(attempts, build_generated_tests_dataset(generated_test_df))


GENERATED_TEST_METRIC_COLUMNS = [
    "generated_test_cc", "generated_test_mi", "generated_test_sloc",
    "generated_test_eloc", "generated_test_coupling", "generated_test_dit",
]


def roll_up_generated_tests(attempts: pd.DataFrame, children: pd.DataFrame) -> pd.DataFrame:
    """Set attempt-level generated-test metrics from the attempt's child test rows.

    Agentic attempts write their tests only as child rows, so the attempt row carries
    no smell string or structural metrics of its own. Where an attempt has children,
    its smell count is their sum, its smell types their union, and each structural
    metric their mean. Attempts without children keep their own values.
    """
    if children.empty or "attempt_id" not in children.columns:
        return attempts
    grouped = children.groupby("attempt_id")
    rolled = pd.DataFrame(index=grouped.size().index)
    if "generated_test_smell_count" in children.columns:
        rolled["generated_test_smell_count"] = grouped["generated_test_smell_count"].sum()
    if "generated_test_smell_types" in children.columns:
        rolled["generated_test_smell_types"] = grouped["generated_test_smell_types"].agg(
            lambda values: json.dumps(sorted({
                name for value in values.dropna() for name in json.loads(value)
            }))
        )
    for column in GENERATED_TEST_METRIC_COLUMNS:
        if column in children.columns:
            rolled[column] = grouped[column].mean()

    out = attempts.copy()
    has_children = out["attempt_id"].isin(rolled.index)
    for column in rolled.columns:
        mapped = out["attempt_id"].map(rolled[column])
        current = out[column] if column in out.columns else pd.Series(pd.NA, index=out.index)
        combined = mapped.where(has_children, current)
        if column == "generated_test_smell_count":
            combined = pd.to_numeric(combined, errors="coerce").astype("Int64")
        elif column != "generated_test_smell_types":
            combined = pd.to_numeric(combined, errors="coerce")
        out[column] = combined
    return out


def build_generated_tests_dataset_from_raw(
    raw_df: pd.DataFrame,
    db_paths: list[str] | tuple[str, ...] = (),
) -> pd.DataFrame:
    """Build a per-generated-test dataset.

    The primary source is the canonical generated-test CSV. SQLite databases are an optional
    secondary source for additional metadata; they are queried when provided.

    Parameters
    ----------
    raw_df:
        The raw ``row_kind='generated_test'`` DataFrame.
    db_paths:
        Optional glob patterns for SQLite databases.
    """
    return build_generated_tests_dataset(raw_df)


def build_tool_generated_test_links(
    db_paths: list[str] | tuple[str, ...] = (),
) -> pd.DataFrame:
    """Build optional raw DB link rows for tool attempts and generated tests."""
    if not db_paths:
        return pd.DataFrame()

    from analysis.db import connect, get_members, get_tool_attempt_generated_tests
    from analysis.files import find_databases

    frames: list[pd.DataFrame] = []
    for db_path in find_databases(list(db_paths)):
        with connect(db_path) as conn:
            links = get_tool_attempt_generated_tests(conn)
            if links.empty:
                continue
            members = get_members(conn)
            merged = links.merge(
                members,
                left_on="member_id",
                right_on="id",
                how="left",
                suffixes=("", "_member"),
            )
            merged["_source_db"] = str(db_path)
            frames.append(merged)

    return pd.concat(frames, ignore_index=True) if frames else pd.DataFrame()


def _baseline_mutants(mutants: pd.DataFrame, reports: pd.DataFrame) -> pd.DataFrame:
    """Restrict mutants to the repository's baseline mutation report.

    Every attempt writes its own mutation report into the same database, and the
    tool lane also records per-attempt targeted baselines (``SourceProject`` scope,
    ``is_baseline`` = 1). The repository baseline is the solution-scope baseline
    report. Databases that predate those columns hold one report and pass through; a
    database that has them but no solution baseline has no baseline profile at all,
    and pooling its attempt reports in place of one would misstate it.
    """
    if (reports.empty or not {"is_baseline", "scope_kind"} <= set(reports.columns)
            or "mutation_testing_report_id" not in mutants.columns):
        return mutants
    baseline = reports[(reports["is_baseline"] == 1) & (reports["scope_kind"] == "Solution")]
    return mutants[mutants["mutation_testing_report_id"].isin(baseline["id"])]


def build_mutation_operators(
    db_paths: list[str] | tuple[str, ...] = (),
) -> pd.DataFrame:
    """Mutation-operator survival profile per repository revision and baseline report.

    Aggregates ``mutants`` by ``mutator_name`` x ``status``. ``survival_rate`` =
    Survived / (Survived + Killed) over covered, non-timeout mutants — higher
    means the test suite misses that operator class more often. This is the
    baseline survival profile; before/after "newly killed" attribution is
    computed separately by ``build_metric_diffs``.
    """
    if not db_paths:
        return pd.DataFrame()

    from analysis.db import connect, get_mutants, get_mutation_reports, get_projects
    from analysis.files import find_databases

    frames: list[pd.DataFrame] = []
    for db_path in find_databases(list(db_paths)):
        with connect(db_path) as conn:
            mut = get_mutants(conn)
            reports = get_mutation_reports(conn)
            projects = get_projects(conn)
        if mut.empty or "mutator_name" not in mut.columns or "status" not in mut.columns:
            continue
        mut = _baseline_mutants(mut, reports)
        if mut.empty:
            continue
        # Preserve the report grain, even when a database contains more than one
        # solution baseline. Consumers can select/aggregate baselines explicitly.
        if "mutation_testing_report_id" not in mut:
            mut = mut.assign(mutation_testing_report_id=pd.NA)
        counts = (mut.groupby(["mutation_testing_report_id", "mutator_name", "status"], dropna=False).size()
                  .unstack(fill_value=0).reset_index())
        if not reports.empty and "project_id" in reports:
            counts = counts.merge(reports[["id", "project_id"]].rename(
                columns={"id": "mutation_testing_report_id"}),
                on="mutation_testing_report_id", how="left", validate="many_to_one")
        elif len(projects) == 1:
            counts["project_id"] = projects["id"].iloc[0]
        else:
            raise ValueError(f"Cannot resolve mutation report repository in {db_path}")
        counts = counts.merge(projects.rename(columns={"id": "project_id", "owner": "repo_owner"}),
                              on="project_id", how="left", validate="many_to_one")
        counts["repository_identity"] = counts["repository_identity"].astype("string").str.strip().replace("", pd.NA).fillna(
            counts["repo_owner"] + "/" + counts["repo_name"]).str.strip().str.lower()
        counts["resolved_commit"] = counts["resolved_commit"].astype("string").str.strip().replace("", pd.NA).fillna(
            counts["last_analyzed_commit"]).str.strip().str.lower()
        counts["repository_key"] = (counts["repository_identity"] + "|"
                                    + counts["resolved_commit"].fillna("").str.lower())
        counts["repository_revision_key"] = counts["repository_key"]
        counts["_source_db"] = str(Path(db_path).resolve())
        frames.append(counts)

    if not frames:
        return pd.DataFrame()
    df = pd.concat(frames, ignore_index=True)
    for status in ("Killed", "Survived", "Timeout", "NoCoverage", "CompileError", "Ignored"):
        df[status] = df[status].fillna(0) if status in df else 0
    killed = df["Killed"]
    survived = df["Survived"]
    total = killed + survived
    if hasattr(total, "where"):
        # survival_rate = Survived / (Survived + Killed); NaN where no killable mutants.
        df["survival_rate"] = (survived / total.where(total > 0))
    else:
        df["survival_rate"] = float("nan")
    return df


# Stryker counts a timed-out mutant as detected.
DETECTED_MUTANT_STATUSES = frozenset({"Killed", "Timeout"})
# Stryker's undetected mutants; with the detected ones they form the score's valid mutants.
UNDETECTED_MUTANT_STATUSES = frozenset({"Survived", "NoCoverage"})


def before_after_diff(
    before: int,
    after: int,
    member: int,
    gap_set: dict,
    covered: set,
    surv_set: dict,
    detected_set: dict,
    mutated: set,
) -> tuple[int | None, int | None]:
    """Lines closed and mutants newly killed for one member between two test runs.

    Sets are keyed by (test_run_id, member_id). A metric is None when either run did
    not measure the member -- no coverage record for lines, no mutants for mutation --
    because every gap or survivor missing from an unmeasured run would otherwise count
    as closed or killed. A newly killed mutant survived the baseline and was detected
    (killed or timed out) in the post-attempt run.
    """
    b, a = (before, member), (after, member)
    lines_closed = (
        len(gap_set.get(b, set()) - gap_set.get(a, set()))
        if b in covered and a in covered else None
    )
    newly_killed = (
        len(surv_set.get(b, set()) & detected_set.get(a, set()))
        if b in mutated and a in mutated else None
    )
    return lines_closed, newly_killed


def method_mutation_score(
    run: int,
    member: int,
    detected_set: dict,
    undetected_set: dict,
    mutated: set,
) -> tuple[float | None, int | None]:
    """Mutation score (percentage points) and valid-mutant count for one member in one run.

    Uses Stryker's definition restricted to the member's mutants: detected / (detected +
    undetected). Ignored, compile-error and static mutants are excluded. Both values are
    None when the run did not mutate the member; the score alone is None when the member
    has no valid mutants.
    """
    k = (run, member)
    if k not in mutated:
        return None, None
    detected = len(detected_set.get(k, set()))
    valid = detected + len(undetected_set.get(k, set()))
    return (100 * detected / valid if valid else None), valid


def build_metric_diffs(
    db_paths: list[str] | tuple[str, ...] = (),
) -> pd.DataFrame:
    """Per-attempt before/after metric diffs against the targeted source member.

    Set differences (see :func:`before_after_diff`):
    - ``lines_closed``        = baseline coverage gaps minus post-attempt gaps
    - ``mutants_newly_killed``= baseline survivors detected in the post-attempt run

    Method-local mutation score (see :func:`method_mutation_score`):
    - ``method_mutation_score_before/after/delta`` in percentage points
    - ``method_mutants_before/after`` = valid mutants behind each score

    An attempt that changed the target itself has no ``lines_closed`` and ``mutants_newly_killed``.
    Its score after is the one of its own version of the method.

    Tool lane uses ``tool_attempts.targeted_baseline_id`` (before) +
    ``post_attempt_test_run_id`` (after) — available now. LLM lane uses
    ``generated_test_executions.baseline_test_run_id`` (before) + ``test_run_id`` (after);
    it activates automatically once those columns are populated (migration
    ``AddGeneratedTestExecutionMemberAndBaseline`` + an experiment re-run).
    """
    if not db_paths:
        return pd.DataFrame()

    from analysis.db import (
        connect,
        get_canonical_attempt_identities,
        get_candidate_methods,
        get_changed_members,
        get_coverage_gaps,
        get_coverage_reports,
        get_generated_test_executions,
        get_generation_attempts,
        get_member_coverages,
        get_mutants,
        get_mutation_reports,
        get_tool_attempts,
        usable_member_line_coverage,
    )
    from analysis.files import find_databases

    rows: list[dict] = []
    for db_path in find_databases(list(db_paths)):
        with connect(db_path) as conn:
            cov_reports = get_coverage_reports(conn)
            gaps = get_coverage_gaps(conn)
            member_covs = get_member_coverages(conn)
            mut_reports = get_mutation_reports(conn)
            mutants = get_mutants(conn)
            tool_attempts = get_tool_attempts(conn)
            cand_methods = get_candidate_methods(conn)
            execs = get_generated_test_executions(conn)
            gen_attempts = get_generation_attempts(conn)
            identities = get_canonical_attempt_identities(conn)
            changed_members = get_changed_members(conn)

        llm_keys = {
            int(row.local_attempt_id): row.attempt_id
            for row in identities[identities["lane"] == "llm"].itertuples()
        }
        agentic_keys = {
            int(row.local_attempt_id): row.attempt_id
            for row in identities[identities["lane"] == "agentic"].itertuples()
        }

        # Only candidate source members are diffed.
        targets = (set(cand_methods["source_member_id"].dropna().astype(int))
                   if not cand_methods.empty else set())

        # The attempt's version of a target that the attempt changed.
        changed = {
            (row.origin_kind, int(row.origin_attempt_id), int(row.member_id)): int(row.changed_member_id)
            for row in changed_members[changed_members["member_id"].isin(targets)
                                       & changed_members["origin_attempt_id"].notna()].itertuples()
        }

        # Keyed by (test_run_id, source member_id): gap lines, and whether the run's
        # coverage recorded the member at all.
        gap_set: dict = {}
        covered: set = set()
        if not cov_reports.empty:
            usable_covs = usable_member_line_coverage(member_covs, cov_reports)
            run_of_report = cov_reports[["id", "test_run_id"]].rename(columns={"id": "coverage_report_id"})
            if not gaps.empty and not usable_covs.empty:
                g = (gaps[gaps["member_id"].isin(targets)]
                     .merge(usable_covs[["coverage_report_id", "member_id"]].drop_duplicates(),
                            on=["coverage_report_id", "member_id"], how="inner", validate="many_to_one")
                     .merge(run_of_report, on="coverage_report_id", how="inner")
                     .dropna(subset=["test_run_id", "member_id"]))
                for (tr, mid), grp in g.groupby(["test_run_id", "member_id"]):
                    gap_set[(int(tr), int(mid))] = set(grp["line_in_method"])
            if not member_covs.empty:
                mc = (usable_covs[usable_covs["member_id"].isin(targets)]
                      .merge(run_of_report, on="coverage_report_id", how="inner")
                      .dropna(subset=["test_run_id", "member_id"]))
                covered = {(int(tr), int(mid)) for tr, mid in zip(mc["test_run_id"], mc["member_id"])}

        # Keyed the same way: surviving, detected and undetected mutant ids, and whether
        # the run mutated the member at all.
        surv_set: dict = {}
        detected_set: dict = {}
        undetected_set: dict = {}
        mutated: set = set()
        if not mutants.empty and not mut_reports.empty and "status" in mutants.columns:
            s = (mutants[mutants["member_id"].isin(targets | set(changed.values()))]
                 .merge(mut_reports[["id", "test_run_id"]].rename(columns={"id": "mutation_testing_report_id"}),
                        on="mutation_testing_report_id", how="inner")
                 .dropna(subset=["test_run_id", "member_id"]))
            if "is_static" in s.columns:
                s = s[~s["is_static"].fillna(False).astype(bool)]
            # Stryker numbers the mutants of each run anew, so version 3's numbers only match while no code changed.
            key_col = next(c for c in ("mutant_id", "stryker_mutant_id", "id") if c in s.columns)
            for (tr, mid), grp in s.groupby(["test_run_id", "member_id"]):
                k = (int(tr), int(mid))
                mutated.add(k)
                surv_set[k] = set(grp.loc[grp["status"] == "Survived", key_col])
                detected_set[k] = set(grp.loc[grp["status"].isin(DETECTED_MUTANT_STATUSES), key_col])
                undetected_set[k] = set(grp.loc[grp["status"].isin(UNDETECTED_MUTANT_STATUSES), key_col])

        def diff(before_run, after_run, member_id, kind, attempt_id):
            if pd.isna(before_run) or pd.isna(after_run) or pd.isna(member_id):
                return None
            b, a, m = int(before_run), int(after_run), int(member_id)
            lines_closed, newly_killed = before_after_diff(
                b, a, m, gap_set, covered, surv_set, detected_set, mutated)
            score_before, n_before = method_mutation_score(b, m, detected_set, undetected_set, mutated)
            # Another version of the method has other lines and mutants, so none of them can be compared one by one.
            version = changed.get((kind, attempt_id, m))
            if version is not None:
                lines_closed = newly_killed = None
            score_after, n_after = method_mutation_score(
                a, m if version is None else version, detected_set, undetected_set, mutated)
            return {
                "lines_closed": lines_closed,
                "mutants_newly_killed": newly_killed,
                "method_mutation_score_before": score_before,
                "method_mutation_score_after": score_after,
                "method_mutation_score_delta": (score_after - score_before
                                                if score_before is not None and score_after is not None
                                                else None),
                "method_mutants_before": n_before,
                "method_mutants_after": n_after,
            }

        cm_member = (cand_methods.set_index("id")["source_member_id"]
                     if not cand_methods.empty else pd.Series(dtype="float64"))

        # Tool lane.
        if not tool_attempts.empty:
            for ta in tool_attempts.itertuples():
                member = cm_member.get(getattr(ta, "candidate_method_id", None))
                d = diff(getattr(ta, "targeted_baseline_id", None),
                         getattr(ta, "post_attempt_test_run_id", None), member, "ToolAttempt", int(ta.id))
                if d is None:
                    continue
                aid = agentic_keys.get(int(ta.id))
                if aid is None:
                    continue
                rows.append({"attempt_id": aid, "lane": "agentic", **d})

        # LLM lane (auto-activates once baseline_test_run_id/test_run_id are populated).
        if (not execs.empty
                and {"baseline_test_run_id", "test_run_id", "generation_attempt_id"} <= set(execs.columns)
                and not gen_attempts.empty and "candidate_method_id" in gen_attempts.columns):
            ga_cm = gen_attempts.set_index("id")["candidate_method_id"]
            for ex in execs.itertuples():
                cmid = ga_cm.get(getattr(ex, "generation_attempt_id", None))
                member = cm_member.get(cmid) if cmid is not None else None
                gaid = int(ex.generation_attempt_id)
                d = diff(getattr(ex, "baseline_test_run_id", None),
                         getattr(ex, "test_run_id", None), member, "LlmAttempt", gaid)
                if d is None:
                    continue
                aid = llm_keys.get(gaid)
                if aid is None:
                    continue
                rows.append({"attempt_id": aid, "lane": "llm", **d})

    if not rows:
        return pd.DataFrame()
    metric_cols = [c for c in rows[0] if c not in ("attempt_id", "lane")]
    return (pd.DataFrame(rows)
            .groupby("attempt_id", as_index=False)
            .agg(lane=("lane", "first"), **{c: (c, "max") for c in metric_cols}))


def save_datasets(
    attempts: pd.DataFrame,
    candidates: pd.DataFrame,
    repositories: pd.DataFrame,
    generated_tests: pd.DataFrame,
    overview: dict,
    output_dir: Path,
    tool_generated_test_links: pd.DataFrame | None = None,
    mutation_operators: pd.DataFrame | None = None,
    repository_families: pd.DataFrame | None = None,
) -> None:
    """Write all datasets to *output_dir*."""
    attempts.to_csv(output_dir / "evaluation_attempts.csv", index=False)
    candidates.to_csv(output_dir / "evaluation_candidates.csv", index=False)
    repositories.to_csv(output_dir / "evaluation_repositories.csv", index=False)
    optional = {
        "generated_tests.csv": generated_tests,
        "tool_generated_test_links.csv": tool_generated_test_links,
        "mutation_operators.csv": mutation_operators,
        "evaluation_repository_families.csv": repository_families,
    }
    for filename, frame in optional.items():
        path = output_dir / filename
        if frame is not None and len(frame.columns):
            frame.to_csv(path, index=False)
        else:
            # Fixed filenames owned by this exporter; never leave a previous
            # cohort's optional data behind when this build did not produce it.
            path.unlink(missing_ok=True)

    with open(output_dir / "evaluation_overview.json", "w", encoding="utf-8") as f:
        json.dump(overview, f, indent=2, default=str)

    rows = [
        {"section": section, "metric": k, "value": v}
        for section, metrics in overview.items()
        for k, v in metrics.items()
    ]
    pd.DataFrame(rows).to_csv(output_dir / "evaluation_overview.csv", index=False)


def run(
    results: list[str] | tuple[str, ...],
    db_paths: list[str] | tuple[str, ...],
    artifacts_root: str | None,
    output_dir: str,
) -> None:
    """Build all datasets from the result files, with the databases where they add to them."""
    out = ensure_output_dir(output_dir)

    print("Loading raw attempts...")
    raw, raw_generated_tests, _ = read_result_grains(list(results))
    print(f"  {len(raw)} raw rows loaded.")

    # Normalize child rows separately so attempt counts cannot be inflated.
    generated_tests = build_generated_tests_dataset_from_raw(raw_generated_tests, db_paths)
    tool_generated_test_links = build_tool_generated_test_links(db_paths)

    attempts = build_attempts_dataset(raw, raw_generated_tests)

    # RQ6 before/after diffs: coverage lines closed + mutants newly killed.
    metric_diffs = build_metric_diffs(db_paths)
    if not metric_diffs.empty and "attempt_id" in attempts.columns:
        attempts = attempts.merge(
            metric_diffs.drop(columns=["lane"], errors="ignore"), on="attempt_id", how="left")

    candidates = build_candidate_summary(attempts)
    repositories = build_repository_summary(candidates)
    repository_families = build_repository_family_summary(repositories)
    overview = build_overview(attempts)

    # RQ6 depth: mutation-operator survival profile.
    mutation_operators = build_mutation_operators(db_paths)
    if not mutation_operators.empty:
        mutation_operators = mutation_operators[
            mutation_operators["repository_key"].isin(attempts.get("repository_key", []))]

    save_datasets(
        attempts,
        candidates,
        repositories,
        generated_tests,
        overview,
        out,
        tool_generated_test_links=tool_generated_test_links,
        mutation_operators=mutation_operators,
        repository_families=repository_families,
    )

    print(f"Datasets written to {out}")
    print(f"  attempts:     {len(attempts):,}")
    print(f"  candidates:   {len(candidates):,}")
    print(f"  repositories: {len(repositories):,}")
    print(f"  repo families: {len(repository_families):,}")
    print(f"  gen. tests:   {len(generated_tests):,}")
    print(f"  tool links:   {len(tool_generated_test_links):,}")
    print(f"  mutation ops:   {len(mutation_operators):,}")
