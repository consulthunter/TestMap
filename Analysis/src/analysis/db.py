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


def task_column(conn: sqlite3.Connection, alias: str) -> str:
    """What an experiment asked for, as a column for a SELECT. A version 3 database has the name of its objective."""
    return f"{alias}.{'task' if _has_column(conn, 'experiment_runs', 'task') else 'objective'} AS task"


def _has_column(conn: sqlite3.Connection, table: str, column: str) -> bool:
    rows = conn.execute(f"PRAGMA table_info({table})").fetchall()
    return any(r[1] == column for r in rows)


def newest_selection(conn: sqlite3.Connection) -> str:
    """What the last selection looked at, as a query to select from.

    Since version 4 every experiment keeps its selection, so ``candidate_inventory`` has a method once for each. A
    version 3 database has only the last one.
    """
    if not _has_column(conn, "candidate_inventory", "experiment_run_id"):
        return "candidate_inventory"
    return """(
        SELECT * FROM candidate_inventory
        WHERE experiment_run_id IS (SELECT experiment_run_id FROM candidate_inventory ORDER BY id DESC LIMIT 1)
    )"""


def chosen_methods(conn: sqlite3.Connection) -> str:
    """The methods that the runs worked on, as a query to select from.

    Since version 4 ``candidate_methods`` only points to the row of the selection, which has the rest.
    """
    if _has_column(conn, "candidate_methods", "source_member_id"):
        return "candidate_methods"
    return """(
        SELECT cm.id, cm.experiment_run_id, cm.candidate_inventory_id, ci.source_member_id, ci.existing_test_member_id,
               ci.source_method_name, ci.source_method_signature, ci.initial_coverage, ci.metric_driven_score,
               ci.test_state, ci.recommended_action
        FROM candidate_methods cm
        JOIN candidate_inventory ci ON ci.id = cm.candidate_inventory_id
    )"""


def _attempts(conn: sqlite3.Connection) -> str:
    """The attempts of models and agents, as a query to select from.

    ``lane`` is ``llm`` or ``agentic``. Since version 4 both are in ``attempts``. A version 3 database has a table for
    each, so their ids repeat: name an attempt by its lane and id. An attempt that never ended is left out, such as after
    a crash. It has no result, and its item starts again.
    """
    if _has_table(conn, "attempts"):
        return """(
            SELECT CASE a.kind WHEN 'Model' THEN 'llm' ELSE 'agentic' END AS lane, a.id, a.candidate_method_id,
                   cm.experiment_run_id, a.experiment_matrix_work_item_id AS work_item_id, a.attempt_number,
                   a.baseline_test_run_id, a.test_run_id, a.answer, a.modified_file_path, a.modified_file_contents
            FROM attempts a
            JOIN candidate_methods cm ON cm.id = a.candidate_method_id
            WHERE a.ended_at IS NOT NULL
        )"""

    def column(table: str, name: str) -> str:
        return f"{table}.{name}" if _has_column(conn, table, name) else "NULL"

    ended = "WHERE generation_attempts.end_time IS NOT NULL" if _has_column(
        conn, "generation_attempts", "end_time") else ""
    return f"""(
        SELECT 'llm' AS lane, generation_attempts.id, generation_attempts.candidate_method_id,
               cm.experiment_run_id, generation_attempts.experiment_matrix_work_item_id AS work_item_id,
               generation_attempts.attempt_number,
               {column("generated_test_executions", "baseline_test_run_id")} AS baseline_test_run_id,
               {column("generated_test_executions", "test_run_id")} AS test_run_id,
               {column("generated_test_executions", "generated_test_code")} AS answer,
               {column("generation_attempts", "modified_file_path")} AS modified_file_path,
               {column("generation_attempts", "modified_file_contents")} AS modified_file_contents
        FROM generation_attempts
        JOIN candidate_methods cm ON cm.id = generation_attempts.candidate_method_id
        LEFT JOIN generated_test_executions
            ON generated_test_executions.generation_attempt_id = generation_attempts.id
        {ended}

        UNION ALL

        SELECT 'agentic', id, candidate_method_id, experiment_run_id, matrix_work_item_id, attempt_number,
               targeted_baseline_id, post_attempt_test_run_id, NULL, NULL, NULL
        FROM tool_attempts
    )"""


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

def get_attempts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return the attempts of models and agents, one row for each, with the runs that measured before and after it."""
    return _query(conn, f"""
        SELECT lane, id, candidate_method_id, experiment_run_id, work_item_id, attempt_number,
               baseline_test_run_id, test_run_id
        FROM {_attempts(conn)}
    """)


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
    """The repository's methods that an attempt changed, and the row of the attempt's version."""
    columns = ["member_id", "changed_member_id", "lane", "attempt_id"]
    if not (_has_column(conn, "members", "origin_attempt_id") and _has_column(conn, "members", "signature")):
        return pd.DataFrame(columns=columns)
    return _query(conn, """
        SELECT o.id AS member_id, c.id AS changed_member_id,
               CASE c.origin_kind WHEN 'LlmAttempt' THEN 'llm' ELSE 'agentic' END AS lane,
               c.origin_attempt_id AS attempt_id
        FROM members c
        JOIN members o ON o.object_id = c.object_id AND o.signature = c.signature AND o.origin_kind = 'Baseline'
        WHERE c.origin_kind <> 'Baseline' AND c.origin_attempt_id IS NOT NULL
    """)


def get_candidate_methods(conn: sqlite3.Connection) -> pd.DataFrame:
    """Candidate methods (maps candidate_method_id -> source_member_id)."""
    return _query(conn, f"SELECT id, source_member_id, existing_test_member_id FROM {chosen_methods(conn)}")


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
            a.lane,
            a.id AS local_attempt_id,
            p.owner,
            p.repo_name,
            er.experiment_series_id,
            er.run_uid,
            {commit} AS resolved_commit,
            w.stable_key,
            a.attempt_number
        FROM {_attempts(conn)} a
        JOIN experiment_runs er ON er.id = a.experiment_run_id
        JOIN projects p ON {of_run}
        JOIN experiment_matrix_work_items w ON w.id = a.work_item_id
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


def get_shared_baseline_bundle(conn: sqlite3.Connection) -> tuple[pd.DataFrame, bool]:
    """The attempts with the baseline they were compared with, and whether the database comes from a producer that
    measures one shared baseline per candidate (``candidate_baselines``)."""
    return get_attempts(conn), _has_table(conn, "candidate_baselines")


def get_tool_attempt_generated_tests(conn: sqlite3.Connection) -> pd.DataFrame:
    """The tests that an agent added or changed. A model's are in the result files."""
    if _has_table(conn, "attempt_tests"):
        return _query(conn, """
            SELECT t.id, t.attempt_id AS tool_attempt_id, t.member_id, t.source_test_mapping_id AS mapping_id
            FROM attempt_tests t
            JOIN attempts a ON a.id = t.attempt_id
            WHERE a.kind = 'Agent'
        """)
    return _query(conn, "SELECT * FROM tool_attempt_generated_tests")


# ---------------------------------------------------------------------------
# Joined datasets
# ---------------------------------------------------------------------------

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
    sql = f"""
        SELECT
            ci.source_member_id,
            o.full_string AS existing_test_class_source,
            f.file_path   AS existing_test_file_path
        FROM {newest_selection(conn)} ci
        JOIN members m ON m.id = ci.existing_test_member_id
        JOIN objects o ON o.id = m.object_id
        JOIN files f   ON f.id = o.file_id
        WHERE ci.existing_test_member_id IS NOT NULL
    """
    return _query(conn, sql)


def get_attempt_artifacts(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return what an attempt left behind, for the failure cases.

    ``prompt`` is the one of a model's last step, which has the whole conversation. An agent's is in its artifact folder.

    Returns columns: lane, attempt_id, prompt, answer, modified_file_path, modified_file_contents, log_path
    """
    steps, attempt = (("attempt_steps", "attempt_id") if _has_table(conn, "attempt_steps")
                      else ("generation_steps", "generation_attempt_id"))
    return _query(conn, f"""
        SELECT a.lane, a.id AS attempt_id, s.prompt, a.answer, a.modified_file_path, a.modified_file_contents,
               tr.log_path
        FROM {_attempts(conn)} a
        LEFT JOIN (
            SELECT {attempt} AS attempt_id, prompt, MAX(step_order)
            FROM {steps}
            WHERE length(prompt) > 0
            GROUP BY {attempt}
        ) s ON s.attempt_id = a.id AND a.lane = 'llm'
        LEFT JOIN test_runs tr ON tr.id = a.test_run_id
    """)
