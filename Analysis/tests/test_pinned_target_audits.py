from __future__ import annotations

import pandas as pd
import pytest

from analysis.audit_evaluation_data import (
    audit_child_provenance,
    audit_pinned_provenance,
)
from analysis.files import read_result_grains
from analysis.normalize import normalize_attempts
from tests.test_assertion_strength import result_row


def _valid_row(**changes) -> dict:
    return result_row(**{"repository_identity": "owner/repository", **changes})


def test_a_valid_row_builds_distinct_family_and_revision_keys():
    normalized = normalize_attempts(pd.DataFrame([_valid_row()]))
    assert normalized.loc[0, "repository_family_key"] == "owner/repository"
    assert "0123456789abcdef0123456789abcdef01234567" in normalized.loc[0, "repository_revision_key"]
    assert not audit_pinned_provenance(normalized)


@pytest.mark.parametrize(
    "changes",
    [
        {"target_id": ""},
        {"resolved_commit": "89abcdef0123456789abcdef0123456789abcdef"},
        {"commit_hash": "89abcdef0123456789abcdef0123456789abcdef"},
        {"target_manifest_sha256": ""},
    ],
)
def test_normalization_rejects_blocking_provenance(changes):
    with pytest.raises(ValueError):
        normalize_attempts(pd.DataFrame([_valid_row(**changes)]))


def test_audit_rejects_success_with_blocking_integrity():
    row = pd.DataFrame([_valid_row(workspace_integrity_status="RevisionMismatch", validated_success=True)])
    findings = audit_pinned_provenance(row)
    assert "success_with_blocking_integrity" in {finding["check"] for finding in findings}


def test_audit_detects_cohort_and_artifact_cross_revision_collisions():
    other = "89abcdef0123456789abcdef0123456789abcdef"
    rows = pd.DataFrame([
        _valid_row(candidate_cohort_id=7, tool_artifact_path="same/path"),
        _valid_row(
            attempt_id="attempt-other", candidate_cohort_id=7, tool_artifact_path="same/path",
            target_id="dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd",
            requested_commit=other, resolved_commit=other, commit_hash=other,
        ),
    ])
    findings = audit_pinned_provenance(rows)
    checks = {finding["check"] for finding in findings}
    assert "cohort_revision_mismatch" in checks
    assert "cross_revision_artifact_path_collision" in checks


def test_child_rows_must_inherit_parent_provenance():
    parent = pd.DataFrame([_valid_row()])
    child = pd.DataFrame([_valid_row(row_kind="generated_test", target_id="d" * 64)])
    findings = audit_child_provenance(parent, child)
    assert findings[0]["check"] == "child_provenance_mismatch"


def test_reader_rejects_other_schemas(tmp_path):
    path = tmp_path / "legacy.csv"
    pd.DataFrame([{"results_schema_version": "2.0", "row_kind": "attempt", "attempt_id": "a"}]).to_csv(path, index=False)
    with pytest.raises(ValueError, match="reads only 5.1"):
        read_result_grains([str(path)])


