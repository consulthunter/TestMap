"""Identity behaviour found wrong on the first multi-target run (the pilot)."""

from __future__ import annotations


def test_canonical_attempt_id_matches_the_producer_key_with_resolved_commit():
    import hashlib
    import sqlite3

    from analysis.db import get_canonical_attempt_identities

    commit = "0123456789abcdef0123456789abcdef01234567"
    conn = sqlite3.connect(":memory:")
    conn.executescript(f"""
        CREATE TABLE projects (id INTEGER PRIMARY KEY, owner TEXT, repo_name TEXT);
        CREATE TABLE experiment_runs (id INTEGER PRIMARY KEY, project_id INTEGER,
            experiment_series_id TEXT, run_uid TEXT, resolved_commit TEXT);
        CREATE TABLE experiment_matrix_work_items (id INTEGER PRIMARY KEY, stable_key TEXT);
        CREATE TABLE candidate_methods (id INTEGER PRIMARY KEY, experiment_run_id INTEGER);
        CREATE TABLE generation_attempts (id INTEGER PRIMARY KEY, candidate_method_id INTEGER,
            experiment_matrix_work_item_id INTEGER, attempt_number INTEGER);
        CREATE TABLE generated_test_executions (generation_attempt_id INTEGER);
        CREATE TABLE tool_attempts (id INTEGER PRIMARY KEY, experiment_run_id INTEGER,
            matrix_work_item_id INTEGER, attempt_number INTEGER, candidate_method_id INTEGER,
            targeted_baseline_id INTEGER, post_attempt_test_run_id INTEGER);
        INSERT INTO projects VALUES (1, 'Owner', 'Repo');
        INSERT INTO experiment_runs VALUES (1, 1, '', 'run-uid', '{commit.upper()}');
        INSERT INTO experiment_matrix_work_items VALUES (1, 'key-1');
        INSERT INTO candidate_methods VALUES (1, 1);
        INSERT INTO generation_attempts VALUES (1, 1, 1, 2);
        INSERT INTO tool_attempts VALUES (1, 1, 1, 1, 1, NULL, NULL);
    """)
    ids = get_canonical_attempt_identities(conn).set_index("lane")["attempt_id"]

    def producer_key(lane: str, attempt: int) -> str:
        # AttemptKeyFactory.Create: repo | commit | series | run uid | lane | stable key | attempt
        material = "|".join(["owner/repo", commit, "", "run-uid", lane, "key-1", str(attempt)])
        return hashlib.sha256(material.encode("utf-8")).hexdigest()

    assert ids["llm"] == producer_key("testmap", 2)
    assert ids["agentic"] == producer_key("agent-tool", 1)

