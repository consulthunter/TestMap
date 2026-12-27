"""The count and strength of assertions, from the result files to the audit."""
from __future__ import annotations

import pandas as pd
import pytest

from analysis.audit_evaluation_data import audit_assertion_strength, run as run_audit
from analysis.build_evaluation_dataset import run as build_datasets
from analysis.files import read_result_grains


COMMIT = "0123456789abcdef0123456789abcdef01234567"
TARGET = "a" * 64
MANIFEST = "b" * 64
SOURCE = "c" * 64


def result_row(row_kind: str = "attempt", **changes) -> dict:
    row = {
        "results_schema_version": "5.0",
        "row_kind": row_kind,
        "attempt_id": "attempt-1",
        "experiment_run_id": 1,
        "experiment_run_uid": "run-1",
        "experiment_series_id": "series-1",
        "producer_lane": "testmap",
        "repo_owner": "owner",
        "repo_name": "repo",
        "repo_url": "https://example.invalid/owner/repo",
        "commit_hash": COMMIT,
        "target_id": TARGET,
        "repository_identity": "owner/repo",
        "requested_commit": COMMIT,
        "resolved_commit": COMMIT,
        "target_manifest_sha256": MANIFEST,
        "target_source_sha256": SOURCE,
        "provenance_policy_version": "pinned-target-v1",
        "workspace_integrity_status": "VerifiedClean",
        "source_member_id": 10,
        "source_method_name": "Compute",
        "source_method_signature": "int Compute()",
        "generation_attempt_id": 11,
        "generated_test_member_id": 20,
        "generated_test_method_name": "Compute_returns_value",
        "failure_kind": "None",
        "assertion_count": 3,
        "assertion_strength": "S3",
        "assertion_kinds": "value=2;error=1",
        "assertion_basis": "Project",
        "assertion_strength_rules": "strength-1",
    }
    row.update(changes)
    return row


def _write(tmp_path, attempts, generated) -> str:
    path = tmp_path / "results.csv"
    pd.DataFrame(attempts).to_csv(path, index=False)
    pd.DataFrame(generated).to_csv(tmp_path / "results-generated-tests.csv", index=False)
    return str(path)


@pytest.mark.parametrize("version", ["3.0", "4.0"])
def test_a_version_3_file_is_refused_with_the_version_to_use(tmp_path, version):
    path = _write(tmp_path, [result_row(results_schema_version=version)], [result_row("generated_test")])

    for command in (lambda: build_datasets([path], (), None, str(tmp_path / "out")),
                    lambda: run_audit([path], (), None, str(tmp_path / "out"))):
        with pytest.raises(ValueError, match=f"{version}.*reads only 5.0.*eval-jan10"):
            command()


def test_datasets_carry_the_count_and_the_label(tmp_path):
    path = _write(tmp_path, [result_row()], [
        result_row("generated_test", assertion_count=2, assertion_strength="S1", assertion_kinds="value=2"),
        result_row("generated_test", generated_test_member_id=21, assertion_count=1,
                   assertion_strength="S2", assertion_kinds="error=1"),
    ])
    build_datasets([path], (), None, str(tmp_path / "out"))

    attempts = pd.read_csv(tmp_path / "out" / "evaluation_attempts.csv")
    assert attempts[["assertion_count", "assertion_strength"]].values.tolist() == [[3, "S3"]]
    generated = pd.read_csv(tmp_path / "out" / "generated_tests.csv")
    assert generated["assertion_strength"].tolist() == ["S1", "S2"]
    assert not list((tmp_path / "out").glob("*assertion*"))


def _audit(attempts: list[dict], generated: list[dict]) -> set[str]:
    findings = audit_assertion_strength(pd.DataFrame(attempts), pd.DataFrame(generated))
    return {finding["check"] for finding in findings}


def test_audit_accepts_measured_and_unread_tests():
    empty = {key: None for key in result_row() if key.startswith("assertion_")}
    assert _audit(
        [result_row(), result_row(attempt_id="attempt-2", **empty)],
        [result_row("generated_test"), result_row("generated_test", attempt_id="attempt-2", **empty)],
    ) == set()


@pytest.mark.parametrize("changes,check", [
    ({"assertion_strength": None}, "assertion_count_without_label"),
    ({"assertion_strength": "S9"}, "assertion_count_without_label"),
    ({"assertion_count": None}, "assertion_count_without_label"),
    ({"assertion_strength_rules": "strength-0"}, "unsupported_assertion_strength_rules"),
    ({"assertion_count": 4}, "assertion_attempt_total_mismatch"),
])
def test_audit_reports_an_inconsistent_attempt(changes, check):
    assert check in _audit([result_row(**changes)], [result_row("generated_test")])


def test_audit_compares_nothing_when_a_test_was_not_read():
    unread = result_row("generated_test", generated_test_member_id=21, assertion_count=None,
                        assertion_strength=None, assertion_strength_rules=None)
    assert _audit([result_row(assertion_count=9)], [result_row("generated_test"), unread]) == set()
