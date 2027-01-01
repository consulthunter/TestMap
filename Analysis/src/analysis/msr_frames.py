"""Consolidate per-repository ``analysis.db`` files into MSR validation frames.

TestMap writes one SQLite database per repository revision. This module reads
those databases and produces one long-format frame per mined construct, keyed by
``repo_key`` so that per-database autoincrement ids never collide.

Frames produced:

``entities``        one row per member and per object (the attribution spine)
``code_metrics``    one row per persisted metric row
``test_smells``     one row per detected smell
``coverage``        one row per member/object coverage row
``mutants``         one row per (member, mutation report) mutant aggregate
``mappings``        one row per source-to-test mapping

Source text (``members.full_string`` / ``objects.full_string``) is deliberately
excluded from the consolidated frames: it is large, and sampling re-reads the
originating database when it materializes rater artifacts.
"""

from __future__ import annotations

import json
import sqlite3
from pathlib import Path
from typing import Iterator, Optional

import pandas as pd

from analysis.db import _has_column, link_columns, metric_entity, mutant_rows
from analysis import tables
from analysis.files import glob_paths


CONSTRUCTS = ("code_metrics", "test_smells", "coverage", "mutants", "mappings")

MUTANT_STATUSES = ("Killed", "Survived", "NoCoverage", "CompileError", "Ignored", "Timeout")


# ---------------------------------------------------------------------------
# Database discovery and identity
# ---------------------------------------------------------------------------

def find_databases(patterns: list[str] | tuple[str, ...]) -> list[Path]:
    """Resolve ``analysis.db`` paths from directories, globs, or explicit files.

    A directory is searched recursively, which avoids relying on the caller's
    shell to leave a glob pattern unexpanded. A folder that ``testmap export tables``
    wrote stands for a database of each repository in it.
    """
    found: list[Path] = []
    for pattern in patterns:
        candidate = Path(pattern)
        if tables.is_export(candidate):
            found.extend(tables.databases(candidate))
        elif candidate.is_dir():
            found.extend(sorted(candidate.rglob("analysis.db")))
        elif candidate.is_file():
            found.append(candidate)
        else:
            found.extend(p for p in glob_paths([pattern]) if p.is_file())

    seen: set[Path] = set()
    unique: list[Path] = []
    for path in found:
        resolved = path.resolve()
        if resolved not in seen:
            seen.add(resolved)
            unique.append(path)
    return unique


def connect_ro(db_path: str | Path) -> sqlite3.Connection:
    """Open a read-only connection."""
    path = Path(db_path)
    if not path.exists():
        raise FileNotFoundError(f"Database not found: {path}")
    return sqlite3.connect(f"file:{path}?mode=ro", uri=True)


def _has_table(conn: sqlite3.Connection, table: str) -> bool:
    row = conn.execute(
        "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?", (table,)
    ).fetchone()
    return row is not None


def _has_columns(conn: sqlite3.Connection, table: str, columns: set[str]) -> bool:
    if not _has_table(conn, table):
        return False
    available = {row[1] for row in conn.execute(f'PRAGMA table_info("{table}")')}
    return columns.issubset(available)


def _query(conn: sqlite3.Connection, sql: str) -> pd.DataFrame:
    return pd.read_sql_query(sql, conn)


def read_identity(conn: sqlite3.Connection, db_path: Path) -> dict:
    """Return repository identity from the ``projects`` table.

    The identity comes from the database rather than the directory layout.
    Output folders nest as ``<owner>/<repo>/<sha>/analysis.db``, so the parent
    directory name is a commit SHA and cannot stand in for a repository key.
    """
    if not _has_table(conn, "projects"):
        return {
            "repo_key": str(db_path.parent),
            "owner": "",
            "repo_name": "",
            "commit_hash": "",
            "project_id": None,
            "db_path": str(db_path),
        }

    df = _query(
        conn,
        "SELECT id, owner, repo_name, last_analyzed_commit FROM projects ORDER BY id LIMIT 1",
    )
    if df.empty:
        return {
            "repo_key": str(db_path.parent),
            "owner": "",
            "repo_name": "",
            "commit_hash": "",
            "project_id": None,
            "db_path": str(db_path),
        }

    row = df.iloc[0]
    owner = str(row["owner"] or "")
    repo = str(row["repo_name"] or "")
    commit = str(row["last_analyzed_commit"] or "")
    return {
        "repo_key": f"{owner}/{repo}@{commit[:12]}",
        "owner": owner,
        "repo_name": repo,
        "commit_hash": commit,
        "project_id": int(row["id"]),
        "db_path": str(db_path),
    }


# ---------------------------------------------------------------------------
# Per-construct readers
# ---------------------------------------------------------------------------

def load_files(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return the file table, referenced by ``file_id`` from the entity spine."""
    if not _has_table(conn, "files"):
        return pd.DataFrame()
    # Version 4 has no hash of a file: the commit says what it holds.
    content_hash = "content_hash" if _has_column(conn, "files", "content_hash") else "NULL AS content_hash"
    return _query(conn, f"""
        SELECT id AS file_id, csharp_project_id, file_path, {content_hash}
        FROM files
    """)


def load_entities(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return the attribution spine: one row per member and per object.

    ``start_line``/``end_line`` are stored zero-based by TestMap. Callers that
    compare against a one-based line number from a report must adjust.

    File paths and content hashes are left out and reached through ``file_id``
    (see :func:`load_files`); at corpus scale they dominate the frame size, and
    sampling re-reads the originating database for source text anyway.
    """
    members = _query(conn, """
        SELECT 'member' AS entity_kind,
               m.id            AS entity_id,
               m.name          AS name,
               m.kind          AS kind,
               m.is_test_member AS is_test,
               m.is_generated  AS is_generated,
               m.start_line_number AS start_line,
               m.end_line_number   AS end_line,
               LENGTH(m.full_string) AS source_chars,
               o.id            AS parent_object_id,
               o.is_test_object AS parent_is_test,
               o.test_framework AS test_framework,
               o.file_id       AS file_id
        FROM members m
        JOIN objects o ON o.id = m.object_id
    """)

    objects = _query(conn, """
        SELECT 'object' AS entity_kind,
               o.id            AS entity_id,
               o.name          AS name,
               o.kind          AS kind,
               o.is_test_object AS is_test,
               0               AS is_generated,
               o.start_line_number AS start_line,
               o.end_line_number   AS end_line,
               LENGTH(o.full_string) AS source_chars,
               NULL            AS parent_object_id,
               o.is_test_object AS parent_is_test,
               o.test_framework AS test_framework,
               o.file_id       AS file_id
        FROM objects o
    """)

    return pd.concat([members, objects], ignore_index=True)


def load_code_metrics(conn: sqlite3.Connection) -> pd.DataFrame:
    if not _has_table(conn, "code_metrics"):
        return pd.DataFrame()
    kind, entity = metric_entity(conn, "code_metrics")
    return _query(conn, f"""
        SELECT id AS observation_id,
               {kind} AS entity_kind,
               {entity} AS entity_id,
               maintainability_index,
               cyclomatic_complexity,
               class_coupling,
               depth_of_inheritance,
               source_lines_of_code,
               executable_lines_of_code
        FROM code_metrics
    """)


def load_test_smells(conn: sqlite3.Connection) -> pd.DataFrame:
    if not _has_table(conn, "test_smells"):
        return pd.DataFrame()
    # Version 4 doesn't repeat the file: it is the one of the smell's type.
    file_path = ("s.file_path" if _has_column(conn, "test_smells", "file_path") else """(
                   SELECT f.file_path FROM objects o JOIN files f ON f.id = o.file_id
                   WHERE o.id = COALESCE(s.object_id, (SELECT m.object_id FROM members m WHERE m.id = s.member_id)))""")
    return _query(conn, f"""
        SELECT id AS observation_id,
               member_id,
               object_id,
               smell_id,
               smell_name,
               {file_path} AS claimed_file_path,
               line      AS claimed_line,
               column    AS claimed_column,
               containing_type_name,
               test_method_name,
               LENGTH(message) AS message_chars
        FROM test_smells s
    """)


def load_coverage(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return member and object coverage rows in one frame."""
    frames: list[pd.DataFrame] = []
    corrected = _has_columns(conn, "coverage_reports", {
        "run_id", "collection_status", "has_usable_coverage", "measurement_policy_version"
    })

    if _has_table(conn, "member_coverages"):
        if corrected and _has_columns(conn, "member_coverages", {
            "object_coverage_id", "source_ordinal", "name", "signature",
            "attribution_status", "attribution_reason", "line_counts_available",
            "branch_counts_available"
        }):
            frames.append(_query(conn, """
            SELECT mc.id AS observation_id,
                   'member' AS entity_kind,
                   mc.member_id AS entity_id,
                   mc.object_coverage_id,
                   mc.coverage_report_id,
                   mc.source_ordinal,
                   NULL AS package_name,
                   mc.name AS raw_name,
                   NULL AS raw_filename,
                   mc.signature AS raw_signature,
                   mc.attribution_status,
                   mc.attribution_reason,
                   mc.line_counts_available,
                   mc.branch_counts_available,
                   mc.line_rate, mc.branch_rate,
                   mc.lines_covered, mc.lines_valid,
                   mc.branches_covered, mc.branches_valid,
                   mc.complexity,
                   cr.run_id AS coverage_run_id,
                   cr.test_run_id,
                   cr.collection_status,
                   cr.collection_reason,
                   cr.successful_collector,
                   cr.has_usable_coverage,
                   cr.measurement_policy_version,
                   cr.raw_object_count, cr.mapped_object_count,
                   cr.raw_member_count, cr.mapped_member_count
            FROM member_coverages mc
            JOIN coverage_reports cr ON cr.id = mc.coverage_report_id
        """))
        else:
            frames.append(_query(conn, """
                SELECT mc.id AS observation_id, 'member' AS entity_kind,
                       mc.member_id AS entity_id, NULL AS object_coverage_id,
                       mc.coverage_report_id, NULL AS source_ordinal,
                       NULL AS package_name, NULL AS raw_name, NULL AS raw_filename,
                       NULL AS raw_signature, 'LegacyNotMeasured' AS attribution_status,
                       NULL AS attribution_reason, NULL AS line_counts_available,
                       NULL AS branch_counts_available, mc.line_rate, mc.branch_rate,
                       mc.lines_covered, mc.lines_valid, mc.branches_covered,
                       mc.branches_valid, mc.complexity, NULL AS coverage_run_id,
                       NULL AS test_run_id, 'LegacyNotMeasured' AS collection_status,
                       NULL AS collection_reason, NULL AS successful_collector,
                       0 AS has_usable_coverage, '' AS measurement_policy_version,
                       NULL AS raw_object_count, NULL AS mapped_object_count,
                       NULL AS raw_member_count, NULL AS mapped_member_count
                FROM member_coverages mc
            """))

    if _has_table(conn, "object_coverages"):
        if corrected and _has_columns(conn, "object_coverages", {
            "source_ordinal", "package_name", "name", "filename", "attribution_status",
            "attribution_reason", "line_counts_available", "branch_counts_available"
        }):
            frames.append(_query(conn, """
            SELECT oc.id AS observation_id,
                   'object' AS entity_kind,
                   oc.object_id AS entity_id,
                   NULL AS object_coverage_id,
                   oc.coverage_report_id,
                   oc.source_ordinal,
                   oc.package_name,
                   oc.name AS raw_name,
                   oc.filename AS raw_filename,
                   NULL AS raw_signature,
                   oc.attribution_status,
                   oc.attribution_reason,
                   oc.line_counts_available,
                   oc.branch_counts_available,
                   oc.line_rate, oc.branch_rate,
                   oc.lines_covered, oc.lines_valid,
                   oc.branches_covered, oc.branches_valid,
                   oc.complexity,
                   cr.run_id AS coverage_run_id,
                   cr.test_run_id,
                   cr.collection_status,
                   cr.collection_reason,
                   cr.successful_collector,
                   cr.has_usable_coverage,
                   cr.measurement_policy_version,
                   cr.raw_object_count, cr.mapped_object_count,
                   cr.raw_member_count, cr.mapped_member_count
            FROM object_coverages oc
            JOIN coverage_reports cr ON cr.id = oc.coverage_report_id
        """))
        else:
            frames.append(_query(conn, """
                SELECT oc.id AS observation_id, 'object' AS entity_kind,
                       oc.object_id AS entity_id, NULL AS object_coverage_id,
                       oc.coverage_report_id, NULL AS source_ordinal,
                       NULL AS package_name, NULL AS raw_name, NULL AS raw_filename,
                       NULL AS raw_signature, 'LegacyNotMeasured' AS attribution_status,
                       NULL AS attribution_reason, NULL AS line_counts_available,
                       NULL AS branch_counts_available, oc.line_rate, oc.branch_rate,
                       oc.lines_covered, oc.lines_valid, oc.branches_covered,
                       oc.branches_valid, oc.complexity, NULL AS coverage_run_id,
                       NULL AS test_run_id, 'LegacyNotMeasured' AS collection_status,
                       NULL AS collection_reason, NULL AS successful_collector,
                       0 AS has_usable_coverage, '' AS measurement_policy_version,
                       NULL AS raw_object_count, NULL AS mapped_object_count,
                       NULL AS raw_member_count, NULL AS mapped_member_count
                FROM object_coverages oc
            """))

    if not frames:
        return pd.DataFrame()
    return pd.concat(frames, ignore_index=True)


def load_mutants(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return one row per (member, report) with mutant status counts.

    Mutants are aggregated rather than exported per row: a single repository can
    hold tens of thousands of them, and the exploratory pass needs per-entity
    distributions. Sampling for the manual attribution sheet re-reads individual
    mutants from the originating database.

    ``unattributed_mutants`` is reported separately by the caller, since rows
    with a NULL ``member_id`` cannot be grouped onto an entity.
    """
    if not _has_table(conn, "mutants"):
        return pd.DataFrame()

    status_cols = ",\n".join(
        f"SUM(CASE WHEN status = '{s}' THEN 1 ELSE 0 END) AS {s.lower()}"
        for s in MUTANT_STATUSES
    )
    return _query(conn, f"""
        SELECT member_id AS entity_id,
               'member'  AS entity_kind,
               mutation_testing_report_id,
               COUNT(*)  AS mutants_total,
               {status_cols},
               SUM(CASE WHEN is_static = 1 THEN 1 ELSE 0 END) AS static_mutants,
               COUNT(DISTINCT mutator_name) AS distinct_mutators
        FROM {mutant_rows(conn)}
        WHERE member_id IS NOT NULL
        GROUP BY member_id, mutation_testing_report_id
    """)


def load_mutant_operators(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return mutant counts per (mutator, status).

    Aggregated in SQL rather than exported per mutant: the corpus holds hundreds
    of thousands of mutants but only tens of operators, so this is the shape that
    answers "which operators survive" without carrying the raw table.
    """
    if not _has_table(conn, "mutants"):
        return pd.DataFrame()

    frame = _query(conn, f"""
        SELECT mutator_name,
               status,
               COUNT(*) AS mutants,
               SUM(CASE WHEN member_id IS NULL THEN 1 ELSE 0 END) AS unattributed,
               SUM(CASE WHEN is_static = 1 THEN 1 ELSE 0 END) AS static_mutants
        FROM {mutant_rows(conn)}
        GROUP BY mutator_name, status
    """)
    if frame.empty:
        return frame

    # Stryker names Linq operators as "Linq method mutation (Count() to Sum())".
    # The parenthetical is the specific rewrite; the prefix is the operator family,
    # and grouping on it keeps a long tail of one-off rewrites readable.
    frame["mutator_family"] = frame["mutator_name"].str.split(" (", regex=False).str[0]
    return frame


def load_raw_mutant_locations(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return per-mutant id, member, and parsed location lines.

    Used by the containment check. ``location`` is stored as a JSON object,
    e.g. ``{"StartLineNumber":14,"EndLineNumber":27,...}``.
    """
    if not _has_table(conn, "mutants"):
        return pd.DataFrame()

    df = _query(conn, f"SELECT id, member_id, status, location FROM {mutant_rows(conn)}")
    if df.empty:
        return df

    def _line(raw, key):
        try:
            return json.loads(raw).get(key)
        except (TypeError, ValueError, AttributeError):
            return None

    df["claimed_start_line"] = df["location"].map(lambda r: _line(r, "StartLineNumber"))
    df["claimed_end_line"] = df["location"].map(lambda r: _line(r, "EndLineNumber"))
    return df.drop(columns=["location"])


def load_test_results(conn: sqlite3.Connection) -> pd.DataFrame:
    """Return one row per executed test.

    ``method_id`` is empty when the runner's test name could not be resolved to a
    member. A version 3 database has 0 there. ``duration`` is a .NET TimeSpan string and is converted to seconds.
    """
    if not _has_table(conn, "test_results"):
        return pd.DataFrame()

    frame = _query(conn, """
        SELECT tr.id AS observation_id,
               tr.test_run_id,
               tr.method_id,
               tr.outcome,
               tr.duration,
               LENGTH(tr.error_message) AS error_message_chars
        FROM test_results tr
    """)
    if frame.empty:
        return frame

    seconds = pd.to_timedelta(frame["duration"], errors="coerce").dt.total_seconds()
    frame["duration_seconds"] = seconds
    return frame.drop(columns=["duration"])


def load_mappings(conn: sqlite3.Connection) -> pd.DataFrame:
    if not _has_table(conn, "source_test_mappings"):
        return pd.DataFrame()

    # Attempt-time mappings persist alongside the baseline ones, keyed to the test member
    # version an attempt produced. The mining layer describes the repository's own tests.
    # Databases from before member versioning have no origin column and hold baseline only.
    baseline_only = ""
    if _has_columns(conn, "members", {"id", "origin_kind"}):
        baseline_only = """
        WHERE stm.test_member_id IN (SELECT id FROM members WHERE origin_kind = 'Baseline')"""
    mappings = _query(conn, f"""
        SELECT stm.id AS observation_id,
               stm.source_member_id,
               stm.test_member_id,
               {link_columns(conn, "stm")},
               stm.access_path_strategy,
               stm.path_length,
               stm.resolver_version
        FROM source_test_mappings stm{baseline_only}
    """)
    if mappings.empty or not _has_table(conn, "source_test_mapping_trace_steps"):
        for column in ("trace_steps", "distinct_relationship_kinds", "distinct_edge_sources"):
            mappings[column] = pd.Series(pd.NA, index=mappings.index, dtype="Int64")
        return mappings

    # Every step is a call that Roslyn found, so a mapping with steps has one kind and one source.
    steps = _query(conn, """
        SELECT source_test_mapping_id AS observation_id,
               COUNT(*) AS trace_steps,
               1 AS distinct_relationship_kinds,
               1 AS distinct_edge_sources
        FROM source_test_mapping_trace_steps
        GROUP BY source_test_mapping_id
    """)
    merged = mappings.merge(steps, on="observation_id", how="left")
    merged["trace_steps"] = merged["trace_steps"].fillna(0).astype(int)
    return merged


def load_report_headers(conn: sqlite3.Connection) -> dict:
    """Return report-level counts used for availability reporting."""
    out = {"coverage_reports": 0, "mutation_reports": 0, "test_runs": 0, "files": 0}
    for table, key in (
        ("coverage_reports", "coverage_reports"),
        ("mutation_testing_reports", "mutation_reports"),
        ("test_runs", "test_runs"),
        ("files", "files"),
    ):
        if _has_table(conn, table):
            out[key] = int(conn.execute(f'SELECT COUNT(*) FROM "{table}"').fetchone()[0])
    return out


# ---------------------------------------------------------------------------
# Whole-repository read
# ---------------------------------------------------------------------------

def read_repository(db_path: str | Path) -> dict:
    """Read one database and return identity plus every construct frame."""
    path = Path(db_path)
    conn = connect_ro(path)
    try:
        identity = read_identity(conn, path)
        bundle = {
            "identity": identity,
            "files": load_files(conn),
            "entities": load_entities(conn),
            "code_metrics": load_code_metrics(conn),
            "test_smells": load_test_smells(conn),
            "coverage": load_coverage(conn),
            "mutants": load_mutants(conn),
            "mutant_operators": load_mutant_operators(conn),
            "mutant_locations": load_raw_mutant_locations(conn),
            "mappings": load_mappings(conn),
            "test_results": load_test_results(conn),
            "reports": load_report_headers(conn),
        }
    finally:
        conn.close()

    repo_key = bundle["identity"]["repo_key"]
    for name, frame in bundle.items():
        if isinstance(frame, pd.DataFrame) and not frame.empty:
            frame.insert(0, "repo_key", repo_key)
    return bundle


def iter_repositories(
    patterns: list[str] | tuple[str, ...],
    limit: Optional[int] = None,
    progress_every: int = 25,
) -> Iterator[dict]:
    """Yield one bundle per database matching *patterns*."""
    paths = find_databases(patterns)
    if limit:
        paths = paths[:limit]
    total = len(paths)
    print(f"Reading {total:,} database(s)")

    for index, path in enumerate(paths, start=1):
        try:
            yield read_repository(path)
        except Exception as exc:  # a corrupt or partial database must not stop the sweep
            print(f"[warn] Could not read {path}: {exc}")
            continue
        if progress_every and index % progress_every == 0:
            print(f"  {index:,}/{total:,}")
