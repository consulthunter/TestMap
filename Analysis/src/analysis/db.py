"""SQLite database helpers for reading TestMap output databases.

All functions return pandas DataFrames. Callers are responsible for
opening and closing connections.
"""

from __future__ import annotations

import sqlite3
import hashlib
from pathlib import Path

import pandas as pd


def connect(db_path: str | Path) -> sqlite3.Connection:
    """Open a read-only connection to a TestMap SQLite database."""
    path = Path(db_path)
    if not path.exists():
        raise FileNotFoundError(f"Database not found: {path}")
    conn = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    conn.row_factory = sqlite3.Row
    return conn


def _query(conn: sqlite3.Connection, sql: str, params: tuple = ()) -> pd.DataFrame:
    return pd.read_sql_query(sql, conn, params=params)


def link_columns(conn: sqlite3.Connection, alias: str) -> str:
    """How a link from a test to a method was found, as columns for a SELECT.

    Version 4 has ``Direct``, ``Helper`` and ``Possible``. A version 3 database keeps its own names in ``link_kind``,
    because its links through interfaces aren't marked. It never compared them with Stryker's report.
    """
    if _has_column(conn, "source_test_mappings", "link_kind"):
        return f"{alias}.link_kind, {alias}.stryker_agrees, {alias}.mutants_reached"
    return f"{alias}.evidence_kind AS link_kind, NULL AS stryker_agrees, NULL AS mutants_reached"


def _has_column(conn: sqlite3.Connection, table: str, column: str) -> bool:
    rows = conn.execute(f"PRAGMA table_info({table})").fetchall()
    return any(r[1] == column for r in rows)


def ended_attempts(conn: sqlite3.Connection) -> str:
    """Return the ``WHERE`` that leaves out an attempt ``ga`` that never ended.

    Its row is there from the start, because what its test adds is saved under its id. One that
    stopped halfway, such as by a crash, has no end and no result, and its item starts again.
    """
    return " WHERE ga.end_time IS NOT NULL" if _has_column(conn, "generation_attempts", "end_time") else ""


def project_join(conn: sqlite3.Connection, table: str, alias: str) -> str:
    """Return the condition that joins ``projects p`` to a row of ``table``.

    A database holds one project. Since version 4 the other tables don't repeat its id, so
    every row belongs to it. A row that an outer join didn't find still gets no project.
    """
    return (f"p.id = {alias}.project_id" if _has_column(conn, table, "project_id")
            else f"{alias}.id IS NOT NULL")


def metric_entity(conn: sqlite3.Connection, alias: str) -> tuple[str, str]:
    """Return what a row of ``code_metrics`` is about, as SQL: ``member`` or ``object``, and its id.

    Version 4 has a column for each. Earlier versions have the kind and the id.
    """
    if _has_column(conn, "code_metrics", "member_id"):
        return (f"CASE WHEN {alias}.member_id IS NULL THEN 'object' ELSE 'member' END",
                f"COALESCE({alias}.member_id, {alias}.object_id)")
    return f"lower({alias}.entity_type)", f"{alias}.entity_id"


def mutant_rows(conn: sqlite3.Connection) -> str:
    """Return what to select mutants from, as SQL: one row for each mutant of each report.

    Version 4 has each mutant once in ``mutants`` and what a report says about it in
    ``mutant_results``. This joins them under the names that version 3 has in one table. The
    location is the one in the repository's code, or for a method that an attempt changed, in
    the attempt's. ``mutant_id`` is the mutant itself, which is the same in every report.
    """
    if not _has_table(conn, "mutant_results"):
        return "mutants"
    return """(
        SELECT r.id, r.mutation_testing_report_id, r.mutant_id, m.member_id, r.stryker_mutant_id,
               m.file_path, m.mutator_name, m.original_code, m.replacement,
               r.status, r.status_reason, r.is_static,
               json_object('StartLineNumber', m.start_line + COALESCE(o.start_line_number, 0),
                           'EndLineNumber', m.end_line + COALESCE(o.start_line_number, 0),
                           'BodyStartPosition', m.start_column, 'BodyEndPosition', m.end_column) AS location
        FROM mutant_results r
        JOIN mutants m ON m.id = r.mutant_id
        LEFT JOIN members o ON o.id = m.member_id
    )"""


def _has_table(conn: sqlite3.Connection, table: str) -> bool:
    row = conn.execute(
        "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?",
        (table,),
    ).fetchone()
    return row is not None


def _optional_table(conn: sqlite3.Connection, table: str) -> pd.DataFrame:
    """Read an additive table, returning an empty frame for legacy databases."""
    if not _has_table(conn, table):
        return pd.DataFrame()
    return _query(conn, f'SELECT * FROM "{table}"')


# ---------------------------------------------------------------------------
# Raw table reads
# ---------------------------------------------------------------------------

def get_generation_attempts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return the attempts of models that ended."""
    return _query(conn, f"SELECT * FROM generation_attempts ga{ended_attempts(conn)}")


def get_tool_attempts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return all rows from tool_attempts."""
    return _query(conn, "SELECT * FROM tool_attempts")


def get_candidates(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return all candidate_methods rows joined with candidate_inventory."""
    sql = f"""
        SELECT
            cm.*,
            p.owner AS repo_owner,
            p.repo_name,
            p.web_url AS repo_url,
            p.last_analyzed_commit AS commit_hash
        FROM candidate_methods cm
        LEFT JOIN candidate_inventory ci ON ci.id = cm.candidate_inventory_id
        LEFT JOIN projects p ON {project_join(conn, "candidate_inventory", "ci")}
    """
    return _query(conn, sql)


def get_coverage_reports(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM coverage_reports")


def get_member_coverages(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM member_coverages")


def get_mutation_reports(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM mutation_testing_reports")


def get_mutants(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return one row for each mutant of each report, see :func:`mutant_rows`."""
    return _query(conn, f"SELECT * FROM {mutant_rows(conn)}")


def get_test_smells(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM test_smells")


def get_source_test_mappings(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM source_test_mappings")


def get_members(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM members")


def get_invocations(conn: sqlite3.Connection) -> pd.DataFrame:
    """Parsed call-site invocations per member."""
    return _query(conn, "SELECT * FROM invocations")


def get_coverage_gaps(conn: sqlite3.Connection) -> pd.DataFrame:
    """Uncovered lines per (coverage_report, source member).

    ``line_in_method`` counts from the method's first line in the same report. Code that an attempt
    adds above a method moves its lines, but not this. Version 3 doesn't save that first line,
    so there it is the line of the file.
    """
    if _has_column(conn, "coverage_gaps", "member_id"):
        return _query(conn, "SELECT id, coverage_report_id, member_id, line_number, "
                            "line_number AS line_in_method FROM coverage_gaps")
    # Since version 4 a gap knows only the coverage of its method.
    return _query(conn, """
        SELECT g.id, mc.coverage_report_id, mc.member_id, g.line_number,
               g.line_number - COALESCE(method.first_line, 0) AS line_in_method
        FROM coverage_gaps g
        JOIN member_coverages mc ON mc.id = g.member_coverage_id
        LEFT JOIN (
            SELECT coverage_report_id, member_id, MIN(first_line) AS first_line
            FROM member_coverages
            GROUP BY coverage_report_id, member_id
        ) method ON method.coverage_report_id = mc.coverage_report_id AND method.member_id = mc.member_id
    """)


def get_changed_members(conn: sqlite3.Connection) -> pd.DataFrame:
    """The repository's methods that an attempt changed, and the row of the attempt's version.

    ``origin_kind`` is ``LlmAttempt`` or ``ToolAttempt``, and ``origin_attempt_id`` the row of that lane's table.
    """
    columns = ["member_id", "changed_member_id", "origin_kind", "origin_attempt_id"]
    if not (_has_column(conn, "members", "origin_attempt_id") and _has_column(conn, "members", "signature")):
        return pd.DataFrame(columns=columns)
    return _query(conn, """
        SELECT o.id AS member_id, c.id AS changed_member_id, c.origin_kind, c.origin_attempt_id
        FROM members c
        JOIN members o ON o.object_id = c.object_id AND o.signature = c.signature AND o.origin_kind = 'Baseline'
        WHERE c.origin_kind <> 'Baseline'
    """)


def get_candidate_methods(conn: sqlite3.Connection) -> pd.DataFrame:
    """Candidate methods (maps candidate_method_id -> source_member_id)."""
    return _query(conn, "SELECT id, source_member_id, existing_test_member_id FROM candidate_methods")


def get_projects(conn: sqlite3.Connection) -> pd.DataFrame:
    """Repository/project rows (owner, repo_name) for building repo-qualified keys."""
    optional = ["last_analyzed_commit", "resolved_commit", "repository_identity"]
    columns = [c if _has_column(conn, "projects", c) else f"NULL AS {c}" for c in optional]
    return _query(conn, "SELECT id, owner, repo_name, " + ", ".join(columns) + " FROM projects")


def usable_member_line_coverage(members: pd.DataFrame, reports: pd.DataFrame) -> pd.DataFrame:
    """Only observations with explicit usable line counts support gap differences.

    Legacy rows without availability metadata remain unmeasured. Where corrected
    attribution metadata exists, only mapped observations are eligible.
    """
    if (members.empty or reports.empty or "line_counts_available" not in members
            or "has_usable_coverage" not in reports):
        return members.iloc[:0].copy()
    valid = pd.to_numeric(members["line_counts_available"], errors="coerce").eq(1)
    if "attribution_status" in members:
        valid &= members["attribution_status"].eq("Mapped")
    usable = pd.to_numeric(reports["has_usable_coverage"], errors="coerce").eq(1)
    if "line_counts_available" in reports:
        usable &= pd.to_numeric(reports["line_counts_available"], errors="coerce").eq(1)
    valid &= members["coverage_report_id"].isin(reports.loc[usable, "id"])
    return members.loc[valid].copy()


def get_canonical_attempt_identities(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return local-to-canonical attempt IDs for both evaluation lanes."""
    # Pinned-target databases record the resolved commit, and the producer's
    # AttemptKeyFactory hashes it; databases without the column predate it.
    # Since version 4 it is saved once, with the project.
    if _has_column(conn, "experiment_runs", "resolved_commit"):
        commit = "er.resolved_commit"
    else:
        commit = "NULL" if _has_column(conn, "experiment_runs", "project_id") else "p.resolved_commit"
    of_run = project_join(conn, "experiment_runs", "er")
    rows = _query(conn, f"""
        SELECT
            'llm' AS lane,
            ga.id AS local_attempt_id,
            p.owner,
            p.repo_name,
            er.experiment_series_id,
            er.run_uid,
            {commit} AS resolved_commit,
            w.stable_key,
            ga.attempt_number
        FROM generation_attempts ga
        JOIN candidate_methods cm ON cm.id = ga.candidate_method_id
        JOIN experiment_runs er ON er.id = cm.experiment_run_id
        JOIN projects p ON {of_run}
        JOIN experiment_matrix_work_items w ON w.id = ga.experiment_matrix_work_item_id

        UNION ALL

        SELECT
            'agentic' AS lane,
            ta.id AS local_attempt_id,
            p.owner,
            p.repo_name,
            er.experiment_series_id,
            er.run_uid,
            {commit} AS resolved_commit,
            w.stable_key,
            ta.attempt_number
        FROM tool_attempts ta
        JOIN experiment_runs er ON er.id = ta.experiment_run_id
        JOIN projects p ON {of_run}
        JOIN experiment_matrix_work_items w ON w.id = ta.matrix_work_item_id
    """)
    if rows.empty:
        rows["attempt_id"] = pd.Series(dtype=str)
        return rows

    def make_id(row: pd.Series) -> str:
        lane = "testmap" if row["lane"] == "llm" else "agent-tool"
        commit = row.get("resolved_commit")
        commit = str(commit).strip().lower() if pd.notna(commit) and str(commit).strip() else ""
        material = "|".join([
            f"{row['owner']}/{row['repo_name']}".strip().lower(),
            *([commit] if commit else []),
            str(row.get("experiment_series_id", "") or "").strip(),
            str(row["run_uid"]).strip(),
            lane,
            str(row["stable_key"]).strip(),
            str(int(row["attempt_number"])),
        ])
        return hashlib.sha256(material.encode("utf-8")).hexdigest()

    rows["attempt_id"] = rows.apply(make_id, axis=1)
    return rows


def get_tool_attempt_post_logs(conn: sqlite3.Connection) -> pd.DataFrame:
    """Map each tool attempt to its post-attempt (integration) test-run log path."""
    return _query(conn, """
        SELECT ta.id AS tool_attempt_id, tr.log_path
        FROM tool_attempts ta
        LEFT JOIN test_runs tr ON tr.id = ta.post_attempt_test_run_id
    """)


def get_generated_test_executions(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM generated_test_executions")


def get_shared_baseline_bundle(
    conn: sqlite3.Connection,
) -> tuple[pd.DataFrame, pd.DataFrame, bool]:
    """Baseline ids each lane compared against, per candidate method.

    Returns LLM-lane rows (candidate_method_id, baseline_test_run_id), tool-lane rows
    (candidate_method_id, targeted_baseline_id), and whether the database comes from a
    producer that measures one shared baseline per candidate (``candidate_baselines``).
    """
    llm = _query(
        conn,
        """
        SELECT ga.candidate_method_id, gte.baseline_test_run_id
        FROM generated_test_executions gte
        JOIN generation_attempts ga ON ga.id = gte.generation_attempt_id
        """,
    )
    tool = _query(conn, "SELECT candidate_method_id, targeted_baseline_id FROM tool_attempts")
    return llm, tool, _has_table(conn, "candidate_baselines")


def get_tool_attempt_generated_tests(conn: sqlite3.Connection) -> pd.DataFrame:
    return _query(conn, "SELECT * FROM tool_attempt_generated_tests")


# ---------------------------------------------------------------------------
# Joined datasets
# ---------------------------------------------------------------------------

def build_llm_attempt_rows(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return one row per LLM generation attempt enriched with candidate and repo metadata."""
    sql = f"""
        SELECT
            ga.*,
            cm.source_member_id,
            p.directory_path AS project_path,
            ga.objective,
            p.owner AS repo_owner,
            p.repo_name,
            p.web_url AS repo_url,
            p.last_analyzed_commit AS commit_hash
        FROM generation_attempts ga
        LEFT JOIN candidate_methods cm ON cm.id = ga.candidate_method_id
        LEFT JOIN candidate_inventory ci ON ci.id = cm.candidate_inventory_id
        LEFT JOIN projects p ON {project_join(conn, "candidate_inventory", "ci")}
    {ended_attempts(conn)}
    """
    return _query(conn, sql)


def build_tool_attempt_rows(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return one row per agentic tool attempt enriched with candidate and repo metadata."""
    sql = f"""
        SELECT
            ta.*,
            cm.source_member_id,
            p.directory_path AS project_path,
            w.objective,
            p.owner AS repo_owner,
            p.repo_name,
            p.web_url AS repo_url,
            p.last_analyzed_commit AS commit_hash
        FROM tool_attempts ta
        LEFT JOIN candidate_methods cm ON cm.id = ta.candidate_method_id
        LEFT JOIN experiment_matrix_work_items w ON w.id = ta.matrix_work_item_id
        LEFT JOIN candidate_inventory ci ON ci.id = cm.candidate_inventory_id
        LEFT JOIN projects p ON {project_join(conn, "candidate_inventory", "ci")}
    """
    return _query(conn, sql)


def build_coverage_delta_rows(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return coverage before/after per attempt where available."""
    sql = f"""
        SELECT
            ga.id AS attempt_id,
            'llm' AS lane,
            gte.final_coverage - gte.coverage_delta AS coverage_before,
            gte.final_coverage AS coverage_after,
            gte.coverage_delta
        FROM generation_attempts ga
        LEFT JOIN generated_test_executions gte ON gte.generation_attempt_id = ga.id
    {ended_attempts(conn)}
    """
    return _query(conn, sql)


def build_mutation_delta_rows(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return mutation score before/after per attempt where available."""
    sql = f"""
        SELECT
            ga.id AS attempt_id,
            'llm' AS lane,
            gte.baseline_mutation_score AS mutation_score_before,
            gte.mutation_score_after,
            gte.mutation_score_delta
        FROM generation_attempts ga
        LEFT JOIN generated_test_executions gte ON gte.generation_attempt_id = ga.id
    {ended_attempts(conn)}
    """
    return _query(conn, sql)


def get_members_with_source(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return member id, name, containing class full_string, and file path."""
    sql = """
        SELECT
            m.id,
            m.name,
            o.full_string AS class_source,
            f.file_path
        FROM members m
        JOIN objects o ON o.id = m.object_id
        JOIN files f   ON f.id = o.file_id
    """
    return _query(conn, sql)


def get_existing_tests_by_source_member(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return source_member_id → existing test class full_string.

    Joins candidate_inventory.existing_test_member_id → members → objects to
    get the full containing test class used as context for the generation attempt.
    """
    sql = """
        SELECT
            ci.source_member_id,
            o.full_string AS existing_test_class_source,
            f.file_path   AS existing_test_file_path
        FROM candidate_inventory ci
        JOIN members m ON m.id = ci.existing_test_member_id
        JOIN objects o ON o.id = m.object_id
        JOIN files f   ON f.id = o.file_id
        WHERE ci.existing_test_member_id IS NOT NULL
    """
    return _query(conn, sql)


def get_llm_final_prompts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return the FinalTest step prompt for each generation attempt.

    The FinalTest prompt contains the full chained conversation history and is
    the most complete record of what was sent to the LLM.  Falls back to the
    highest-order step with a non-null prompt when FinalTest is absent.
    """
    sql = """
        SELECT
            gs.generation_attempt_id AS attempt_id,
            gs.prompt
        FROM generation_steps gs
        INNER JOIN (
            SELECT
                generation_attempt_id,
                MAX(step_order) AS max_order
            FROM generation_steps
            WHERE prompt IS NOT NULL AND length(prompt) > 0
            GROUP BY generation_attempt_id
        ) last ON last.generation_attempt_id = gs.generation_attempt_id
               AND last.max_order = gs.step_order
        WHERE gs.prompt IS NOT NULL AND length(gs.prompt) > 0
    """
    return _query(conn, sql)


def get_llm_attempt_artifacts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Fetch artifact content for LLM failure case enrichment.

    Joins generation_attempts → generated_test_executions → test_runs.
    The test_run FK on generated_test_executions is new; this function detects
    its presence at runtime and falls back to NULL log_path when absent.

    Returns columns: attempt_id, modified_file_contents, modified_file_path,
                     generated_test_code, log_path
    """
    if _has_column(conn, "generated_test_executions", "test_run_id"):
        sql = """
            SELECT
                ga.id                  AS attempt_id,
                ga.patch_json,
                ga.modified_file_contents,
                ga.modified_file_path,
                gte.generated_test_code,
                tr.log_path
            FROM generation_attempts ga
            LEFT JOIN generated_test_executions gte ON gte.generation_attempt_id = ga.id
            LEFT JOIN test_runs tr ON tr.id = gte.test_run_id
        """
    else:
        sql = """
            SELECT
                ga.id                  AS attempt_id,
                ga.patch_json,
                ga.modified_file_contents,
                ga.modified_file_path,
                gte.generated_test_code,
                NULL AS log_path
            FROM generation_attempts ga
            LEFT JOIN generated_test_executions gte ON gte.generation_attempt_id = ga.id
        """
    return _query(conn, sql)
