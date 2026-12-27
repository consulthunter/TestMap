"""Data completeness auditor for evaluation datasets.

Checks that evaluation data is analyzable before notebook work begins.

Outputs:
  audit_report.json
  audit_report.csv
  audit_report.md
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Optional

import pandas as pd

from analysis.files import (
    ensure_output_dir,
    find_databases,
    read_result_grains,
)
from analysis.build_evaluation_dataset import (
    build_attempts_dataset,
    build_generated_tests_dataset_from_raw,
)
from analysis.schema import (
    ASSERTION_STRENGTH_RULES,
    ASSERTION_STRENGTH_UNKNOWN,
    ASSERTION_STRENGTHS,
)


# ---------------------------------------------------------------------------
# Individual checks
# ---------------------------------------------------------------------------

def audit_missing_coverage(df: pd.DataFrame) -> list[dict]:
    findings = []
    for col in ("coverage_before", "coverage_after"):
        n = int(df[col].isna().sum()) if col in df.columns else len(df)
        if n > 0:
            findings.append({
                "check": f"missing_{col}",
                "severity": "warning",
                "count": n,
                "detail": f"{n} attempts are missing {col}.",
            })
    return findings


def audit_missing_mutation(df: pd.DataFrame) -> list[dict]:
    findings = []
    for col in ("mutation_score_before", "mutation_score_after"):
        n = int(df[col].isna().sum()) if col in df.columns else len(df)
        if n > 0:
            findings.append({
                "check": f"missing_{col}",
                "severity": "warning",
                "count": n,
                "detail": f"{n} attempts are missing {col}.",
            })
    return findings


def audit_missing_tokens(df: pd.DataFrame) -> list[dict]:
    findings = []
    col = "total_tokens"
    if col in df.columns:
        n = int(df[col].isna().sum())
        if n > 0:
            findings.append({
                "check": "missing_total_tokens",
                "severity": "info",
                "count": n,
                "detail": f"{n} attempts have no token data (expected for some tools).",
            })
    return findings


def audit_token_usage(df: pd.DataFrame) -> list[dict]:
    """Audit split components, classification metadata, and derived totals."""
    findings: list[dict] = []
    required = {"usage_status", "input_tokens", "output_tokens", "total_tokens"}
    if not required <= set(df.columns):
        return findings

    status = df["usage_status"].fillna("").astype(str)
    input_tokens = pd.to_numeric(df["input_tokens"], errors="coerce")
    output_tokens = pd.to_numeric(df["output_tokens"], errors="coerce")
    total_tokens = pd.to_numeric(df["total_tokens"], errors="coerce")
    complete = status.isin({"complete-reported", "complete-estimated"})
    valid_statuses = {
        "complete-reported", "complete-estimated", "partial", "missing", "not-applicable"
    }
    invalid_status = ~status.isin(valid_statuses)
    if invalid_status.any():
        findings.append({"check": "invalid_token_usage_status", "severity": "error",
                         "count": int(invalid_status.sum()),
                         "detail": "Token usage status is outside the accounting vocabulary."})
    contradictory = complete & total_tokens.ne(input_tokens + output_tokens)
    if contradictory.any():
        findings.append({"check": "contradictory_token_total", "severity": "error",
                         "count": int(contradictory.sum()),
                         "detail": "Complete token totals must equal input plus output."})
    incomplete_complete = complete & (input_tokens.isna() | output_tokens.isna())
    if incomplete_complete.any():
        findings.append({"check": "complete_usage_missing_component", "severity": "error",
                         "count": int(incomplete_complete.sum()),
                         "detail": "Complete usage rows require both token components."})
    partial = status.eq("partial")
    invalid_partial = partial & (
        (input_tokens.isna() & output_tokens.isna()) | total_tokens.notna()
    )
    if invalid_partial.any():
        findings.append({"check": "invalid_partial_token_usage", "severity": "error",
                         "count": int(invalid_partial.sum()),
                         "detail": "Partial usage requires a known component and a null total."})
    empty_status = status.isin({"missing", "not-applicable"})
    invalid_empty = empty_status & (
        input_tokens.notna() | output_tokens.notna() | total_tokens.notna()
    )
    if invalid_empty.any():
        findings.append({"check": "invalid_empty_token_usage", "severity": "error",
                         "count": int(invalid_empty.sum()),
                         "detail": "Missing/not-applicable usage cannot contain canonical tokens."})
    source = df.get("usage_source", pd.Series("", index=df.index)).fillna("").astype(str).str.strip()
    policy = df.get("usage_policy_version", pd.Series("", index=df.index)).fillna("").astype(str).str.strip()
    observed = status.isin({"complete-reported", "complete-estimated", "partial"})
    if (observed & source.eq("")).any():
        mask = observed & source.eq("")
        findings.append({"check": "missing_token_source", "severity": "error",
                         "count": int(mask.sum()), "detail": "Observed usage requires a source."})
    if (observed & policy.eq("")).any():
        mask = observed & policy.eq("")
        findings.append({"check": "missing_token_policy", "severity": "error",
                         "count": int(mask.sum()), "detail": "Observed usage requires a policy version."})
    negative = (input_tokens < 0) | (output_tokens < 0) | (total_tokens < 0)
    if negative.any():
        findings.append({"check": "negative_token_count", "severity": "error",
                         "count": int(negative.sum()), "detail": "Token counts cannot be negative."})
    saturated = (input_tokens > 2_147_483_647) | (output_tokens > 2_147_483_647) | (
        total_tokens > 2_147_483_647
    )
    if saturated.any():
        findings.append({"check": "token_count_out_of_range", "severity": "error",
                         "count": int(saturated.sum()),
                         "detail": "Token counts exceed the persisted integer range."})
    cumulative_fields = {"cumulative_input_tokens", "cumulative_output_tokens", "cumulative_tokens"}
    if cumulative_fields <= set(df.columns):
        cumulative_input = pd.to_numeric(df["cumulative_input_tokens"], errors="coerce")
        cumulative_output = pd.to_numeric(df["cumulative_output_tokens"], errors="coerce")
        cumulative_total = pd.to_numeric(df["cumulative_tokens"], errors="coerce")
        bad_cumulative = cumulative_total.notna() & cumulative_total.ne(cumulative_input + cumulative_output)
        if bad_cumulative.any():
            findings.append({"check": "contradictory_cumulative_token_total", "severity": "error",
                             "count": int(bad_cumulative.sum()),
                             "detail": "Cumulative total must equal cumulative input plus output."})
    return findings


def audit_duplicate_rows(df: pd.DataFrame) -> list[dict]:
    findings = []
    if "attempt_id" in df.columns:
        n_dupes = int(df.duplicated(subset=["attempt_id"]).sum())
        if n_dupes > 0:
            findings.append({
                "check": "duplicate_attempt_ids",
                "severity": "error",
                "count": n_dupes,
                "detail": f"{n_dupes} duplicate attempt_id values found.",
            })
    if "candidate_key" in df.columns and "lane" in df.columns:
        # More than one row per (candidate_key, lane) is expected — skip
        pass
    return findings


def audit_lane_labels(df: pd.DataFrame) -> list[dict]:
    findings = []
    if "lane" not in df.columns:
        return [{"check": "missing_lane_column", "severity": "error", "count": len(df),
                 "detail": "No 'lane' column found."}]
    unexpected = df[~df["lane"].isin(("llm", "agentic"))]["lane"].unique().tolist()
    if unexpected:
        findings.append({
            "check": "unexpected_lane_values",
            "severity": "error",
            "count": len(unexpected),
            "detail": f"Unexpected lane values after normalization: {unexpected}",
        })
    return findings


def audit_agentic_no_post_attempt(df: pd.DataFrame) -> list[dict]:
    findings = []
    if "lane" not in df.columns:
        return findings
    agentic = df[df["lane"] == "agentic"]
    if agentic.empty:
        return findings
    if "tool_post_attempt_test_run_id" in agentic.columns:
        measurable = agentic.get("tool_run_status", pd.Series("", index=agentic.index)).fillna("").eq("Completed")
        n = int(agentic.loc[measurable, "tool_post_attempt_test_run_id"].isna().sum())
        if n > 0:
            findings.append({
                "check": "agentic_missing_post_attempt_measurement",
                "severity": "warning",
                "count": n,
                "detail": f"{n} completed agentic attempts have no post-attempt test run ID.",
            })
    return findings


def audit_agentic_identity_and_artifacts(df: pd.DataFrame) -> list[dict]:
    findings = []
    if "lane" not in df.columns:
        return findings
    agentic = df[df["lane"] == "agentic"]
    if agentic.empty:
        return findings
    if "tool_attempt_id" not in agentic.columns:
        findings.append({
            "check": "missing_tool_attempt_id_column",
            "severity": "error",
            "count": len(agentic),
            "detail": "Agentic analysis requires tool_attempt_id.",
        })
    else:
        missing = agentic["tool_attempt_id"].isna() | agentic["tool_attempt_id"].astype(str).str.strip().eq("")
        if missing.any():
            findings.append({
                "check": "missing_tool_attempt_id",
                "severity": "error",
                "count": int(missing.sum()),
                "detail": "Agentic rows must have non-empty tool_attempt_id values.",
            })
    if "tool_artifact_path" in agentic.columns:
        missing_artifact = agentic["tool_artifact_path"].isna() | agentic["tool_artifact_path"].astype(str).str.strip().isin(["", "nan"])
        if missing_artifact.any():
            findings.append({
                "check": "agentic_missing_artifact_path",
                "severity": "warning",
                "count": int(missing_artifact.sum()),
                "detail": "Agentic attempts are missing artifact paths for qualitative drill-down.",
            })
    return findings


def audit_outcome_classification(df: pd.DataFrame) -> list[dict]:
    if "outcome_classification" not in df.columns:
        return [{
            "check": "missing_outcome_classification",
            "severity": "error",
            "count": len(df),
            "detail": "Normalized attempts must include outcome_classification.",
        }]
    missing = df["outcome_classification"].isna() | df["outcome_classification"].astype(str).str.strip().eq("")
    if missing.any():
        return [{
            "check": "unclassified_attempts",
            "severity": "warning",
            "count": int(missing.sum()),
            "detail": "Some attempts could not be assigned a normalized outcome classification.",
        }]
    return []


def audit_generated_test_links(df: pd.DataFrame) -> list[dict]:
    findings = []
    if "generated_test_count" not in df.columns:
        return findings
    agentic = df[df.get("lane", pd.Series("", index=df.index)) == "agentic"]
    if agentic.empty:
        return findings
    changed = agentic.get("produced_change", pd.Series(False, index=agentic.index)).fillna(False)
    missing_links = changed & pd.to_numeric(agentic["generated_test_count"], errors="coerce").fillna(0).eq(0)
    if missing_links.any():
        findings.append({
            "check": "agentic_missing_generated_test_links",
            "severity": "warning",
            "count": int(missing_links.sum()),
            "detail": "Agentic attempts with changes have no generated/linked tests.",
        })
    return findings


def audit_missing_repo_metadata(df: pd.DataFrame) -> list[dict]:
    findings = []
    for col in ("repo_owner", "repo_name", "commit_hash"):
        if col in df.columns:
            n = int(df[col].isna().sum()) + int((df[col] == "").sum())
            if n > 0:
                findings.append({
                    "check": f"missing_{col}",
                    "severity": "warning",
                    "count": n,
                    "detail": f"{n} attempts are missing {col}.",
                })
    return findings


def audit_pinned_provenance(df: pd.DataFrame) -> list[dict]:
    """Return blocking findings for the schema 3.0 reproducibility contract."""
    findings: list[dict] = []
    required = (
        "target_id", "repository_identity", "requested_commit", "resolved_commit",
        "target_manifest_sha256", "target_source_sha256",
        "provenance_policy_version", "workspace_integrity_status",
    )
    for column in required:
        if column not in df.columns:
            findings.append({"check": f"missing_{column}_column", "severity": "error", "count": len(df),
                             "detail": f"Schema 3.0 requires {column}."})
            continue
        blank = df[column].isna() | df[column].astype(str).str.strip().eq("")
        if blank.any():
            findings.append({"check": f"missing_{column}", "severity": "error", "count": int(blank.sum()),
                             "detail": f"{int(blank.sum())} attempts are missing {column}."})

    if {"requested_commit", "resolved_commit"} <= set(df.columns):
        requested = df["requested_commit"].astype(str).str.strip().str.lower()
        resolved = df["resolved_commit"].astype(str).str.strip().str.lower()
        mismatch = ~requested.eq(resolved)
        if mismatch.any():
            findings.append({"check": "requested_resolved_commit_mismatch", "severity": "error",
                             "count": int(mismatch.sum()), "detail": "Requested and resolved commits differ."})
        if "commit_hash" in df.columns:
            alias_mismatch = ~df["commit_hash"].astype(str).str.strip().str.lower().eq(resolved)
            if alias_mismatch.any():
                findings.append({"check": "legacy_commit_alias_mismatch", "severity": "error",
                                 "count": int(alias_mismatch.sum()), "detail": "commit_hash differs from resolved_commit."})

    if {"target_id", "repository_identity", "resolved_commit"} <= set(df.columns):
        identities = df.groupby("target_id", dropna=False)[["repository_identity", "resolved_commit"]].nunique(dropna=False)
        conflicts = identities.gt(1).any(axis=1)
        if conflicts.any():
            findings.append({"check": "target_identity_collision", "severity": "error",
                             "count": int(conflicts.sum()), "detail": "A target_id maps to multiple repository revisions."})

    if {"candidate_cohort_id", "resolved_commit"} <= set(df.columns):
        cohort = df.dropna(subset=["candidate_cohort_id"]).groupby("candidate_cohort_id")["resolved_commit"].nunique()
        conflicts = cohort.gt(1)
        if conflicts.any():
            findings.append({"check": "cohort_revision_mismatch", "severity": "error",
                             "count": int(conflicts.sum()), "detail": "A candidate cohort spans multiple resolved commits."})

    if "workspace_integrity_status" in df.columns:
        verified = {"VerifiedClean", "VerifiedExpectedChanges"}
        validated = df.get("validated_success", pd.Series(False, index=df.index)).fillna(False).astype(bool)
        positive = df.get("positive_impact", pd.Series(False, index=df.index)).fillna(False).astype(bool)
        blocking_success = (validated | positive) & ~df["workspace_integrity_status"].isin(verified)
        if blocking_success.any():
            findings.append({"check": "success_with_blocking_integrity", "severity": "error",
                             "count": int(blocking_success.sum()),
                             "detail": "Validated or positive-impact rows have blocking workspace integrity."})

    if {"tool_artifact_path", "resolved_commit"} <= set(df.columns):
        nonblank = df[df["tool_artifact_path"].fillna("").astype(str).str.strip().ne("")]
        collisions = nonblank.groupby("tool_artifact_path")["resolved_commit"].nunique().gt(1)
        if collisions.any():
            findings.append({"check": "cross_revision_artifact_path_collision", "severity": "error",
                             "count": int(collisions.sum()), "detail": "An artifact path is shared by multiple revisions."})
    return findings


def audit_child_provenance(attempts: pd.DataFrame, children: pd.DataFrame) -> list[dict]:
    """Ensure generated-test rows inherit their parent attempt provenance exactly."""
    if attempts.empty or children.empty or "attempt_id" not in attempts.columns or "attempt_id" not in children.columns:
        return []
    fields = [
        "target_id", "repository_identity", "requested_commit", "resolved_commit",
        "target_manifest_sha256", "target_source_sha256", "provenance_policy_version",
        "workspace_integrity_status",
    ]
    available = [field for field in fields if field in attempts.columns and field in children.columns]
    parent = attempts.drop_duplicates("attempt_id").set_index("attempt_id")[available]
    joined = children.join(parent, on="attempt_id", rsuffix="_parent")
    mismatch = pd.Series(False, index=joined.index)
    for field in available:
        mismatch |= joined[field].fillna("").astype(str).ne(joined[f"{field}_parent"].fillna("").astype(str))
    if mismatch.any():
        return [{"check": "child_provenance_mismatch", "severity": "error", "count": int(mismatch.sum()),
                 "detail": "Generated-test rows do not inherit parent attempt provenance."}]
    return []


def _assertion_finding(check: str, count: int, detail: str) -> dict:
    return {"check": check, "severity": "error", "count": int(count), "detail": detail}


def _blank(series: pd.Series) -> pd.Series:
    return series.isna() | series.astype(str).str.strip().isin({"", "nan", "<NA>"})


def audit_assertion_strength(attempts: pd.DataFrame, generated_tests: pd.DataFrame) -> list[dict]:
    """Every assertion count needs its label and its rules, and attempts have to add up."""
    findings: list[dict] = []
    if attempts.empty:
        return findings

    for grain, frame in (("attempt", attempts), ("generated-test", generated_tests)):
        if frame.empty:
            continue
        counted = pd.to_numeric(frame["assertion_count"], errors="coerce").notna()
        known = frame["assertion_strength"].isin([*ASSERTION_STRENGTHS, ASSERTION_STRENGTH_UNKNOWN])
        unlabelled = (counted & ~known) | (~counted & ~_blank(frame["assertion_strength"]))
        if unlabelled.any():
            findings.append(_assertion_finding(
                "assertion_count_without_label", int(unlabelled.sum()),
                f"A {grain} row has an assertion count or a strength label, but not both.",
            ))
        other_rules = counted & ~frame["assertion_strength_rules"].eq(ASSERTION_STRENGTH_RULES)
        if other_rules.any():
            findings.append(_assertion_finding(
                "unsupported_assertion_strength_rules", int(other_rules.sum()),
                f"A {grain} row was labelled with other rules than {ASSERTION_STRENGTH_RULES}.",
            ))

    if not generated_tests.empty:
        # An attempt adds up its tests; one that has a test without a count can't be checked.
        counts = pd.to_numeric(generated_tests["assertion_count"], errors="coerce")
        sums = counts.groupby(generated_tests["attempt_id"]).agg(lambda x: x.sum(skipna=False))
        own = pd.to_numeric(attempts["assertion_count"], errors="coerce")
        expected = attempts["attempt_id"].map(sums)
        mismatch = expected.notna() & own.notna() & own.ne(expected)
        if mismatch.any():
            findings.append(_assertion_finding(
                "assertion_attempt_total_mismatch", int(mismatch.sum()),
                "The assertion count of an attempt isn't the sum of its generated tests.",
            ))
    return findings


def audit_shared_baselines(
    llm: pd.DataFrame,
    tool: pd.DataFrame,
    shared_baseline_producer: bool,
) -> list[dict]:
    """Both lanes must compare a candidate against one targeted baseline.

    Databases written before the shared baseline (no ``candidate_baselines`` table) measured
    a baseline per LLM attempt, so a mismatch there is expected and reported as info.
    """
    frames = []
    if not llm.empty and "baseline_test_run_id" in llm.columns:
        frames.append(llm.rename(columns={"baseline_test_run_id": "baseline_id"})
                      [["candidate_method_id", "baseline_id"]])
    if not tool.empty and "targeted_baseline_id" in tool.columns:
        frames.append(tool.rename(columns={"targeted_baseline_id": "baseline_id"})
                      [["candidate_method_id", "baseline_id"]])
    if not frames:
        return []

    ids = pd.concat(frames, ignore_index=True).dropna(subset=["baseline_id"])
    per_candidate = ids.groupby("candidate_method_id")["baseline_id"].nunique()
    mixed = per_candidate[per_candidate > 1]
    if mixed.empty:
        return []

    if shared_baseline_producer:
        return [{
            "check": "candidate_baseline_mismatch",
            "severity": "error",
            "count": int(len(mixed)),
            "detail": (f"{len(mixed)} candidates were compared against more than one targeted "
                       f"baseline across lanes or attempts (candidate_method_id: "
                       f"{sorted(int(x) for x in mixed.index)})."),
        }]
    return [{
        "check": "legacy_per_attempt_baselines",
        "severity": "info",
        "count": int(len(mixed)),
        "detail": (f"{len(mixed)} candidates use per-attempt LLM baselines; this database "
                   f"predates the shared per-candidate baseline."),
    }]


# ---------------------------------------------------------------------------
# Report builder
# ---------------------------------------------------------------------------

def build_audit_report(findings: list[dict], df: pd.DataFrame) -> dict:
    errors = [f for f in findings if f["severity"] == "error"]
    warnings = [f for f in findings if f["severity"] == "warning"]
    infos = [f for f in findings if f["severity"] == "info"]
    return {
        "summary": {
            "total_attempts": len(df),
            "error_count": len(errors),
            "warning_count": len(warnings),
            "info_count": len(infos),
            "pass": len(errors) == 0,
        },
        "findings": findings,
    }


def _write_markdown_report(report: dict, path: Path) -> None:
    lines = ["# Audit Report\n"]
    summary = report["summary"]
    lines += [
        f"- Total attempts: {summary['total_attempts']}",
        f"- Errors: {summary['error_count']}",
        f"- Warnings: {summary['warning_count']}",
        f"- Infos: {summary['info_count']}",
        f"- Pass: {'yes' if summary['pass'] else 'NO — errors found'}",
        "",
    ]
    for f in report["findings"]:
        icon = {"error": "❌", "warning": "⚠️", "info": "ℹ️"}.get(f["severity"], "•")
        lines.append(f"{icon} **{f['check']}** (n={f['count']}): {f['detail']}")
    path.write_text("\n".join(lines), encoding="utf-8")


def run(
    results: list[str] | tuple[str, ...],
    db_paths: list[str] | tuple[str, ...],
    artifacts_root: Optional[str],
    output_dir: str,
) -> bool:
    """Entry point for the ``audit`` CLI command."""
    out = ensure_output_dir(output_dir)

    raw, generated, _ = read_result_grains(list(results))
    df = build_attempts_dataset(raw, generated)
    normalized_generated = build_generated_tests_dataset_from_raw(generated)

    findings: list[dict] = []
    findings += audit_lane_labels(df)
    findings += audit_missing_coverage(df)
    findings += audit_missing_mutation(df)
    findings += audit_missing_tokens(df)
    findings += audit_token_usage(df)
    findings += audit_duplicate_rows(df)
    findings += audit_agentic_identity_and_artifacts(df)
    findings += audit_agentic_no_post_attempt(df)
    findings += audit_generated_test_links(df)
    findings += audit_outcome_classification(df)
    findings += audit_missing_repo_metadata(df)
    findings += audit_pinned_provenance(df)
    findings += audit_child_provenance(raw, generated)
    findings += audit_assertion_strength(df, normalized_generated)
    from analysis.db import connect, get_shared_baseline_bundle

    for db_path in find_databases(list(db_paths)):
        with connect(db_path) as connection:
            findings += audit_shared_baselines(*get_shared_baseline_bundle(connection))

    report = build_audit_report(findings, df)

    with open(out / "audit_report.json", "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2, default=str)

    pd.DataFrame(findings).to_csv(out / "audit_report.csv", index=False)
    _write_markdown_report(report, out / "audit_report.md")

    status = "PASS" if report["summary"]["pass"] else "FAIL"
    print(f"Audit {status}: {report['summary']['error_count']} errors, "
          f"{report['summary']['warning_count']} warnings. "
          f"Report written to {out}")
    return bool(report["summary"]["pass"])
