"""The readers give the same rows for a version 3 database and for one of version 4, which keeps each fact once."""

from __future__ import annotations

import sqlite3

import pytest

from analysis.candidate_paths import _load_member_metrics
from analysis.db import get_coverage_gaps, get_generation_attempts, get_mutants
from analysis.msr_checks import check_test_results
from analysis.msr_frames import (
    load_code_metrics, load_entities, load_files, load_mutant_operators, load_mutants, load_raw_mutant_locations,
    load_test_results, load_test_smells,
)

SHARED = """
    CREATE TABLE objects (id, file_id, name, kind, is_test_object, start_line_number, end_line_number, full_string,
        test_framework);
    CREATE TABLE members (id, object_id, name, kind, is_test_member, is_generated, start_line_number, end_line_number,
        full_string);
    INSERT INTO objects VALUES (1, 5, 'T', 'class', 1, 1, 9, 'class T', 'xUnit');
    INSERT INTO members VALUES (10, 1, 'X', 'method', 1, 0, 2, 4, 'void X()');
"""
METRICS = "maintainability_index, cyclomatic_complexity, class_coupling, depth_of_inheritance, source_lines_of_code, " \
          "executable_lines_of_code"
SMELL = "smell_id, smell_name, line, column, containing_type_name, test_method_name, message"

VERSION_3 = f"""
    CREATE TABLE files (id, csharp_project_id, file_path, content_hash);
    CREATE TABLE code_metrics (id, entity_type, entity_id, {METRICS});
    CREATE TABLE coverage_gaps (id, coverage_report_id, member_id, line_number);
    CREATE TABLE test_smells (id, member_id, object_id, file_path, {SMELL});
    CREATE TABLE test_results (id, test_run_id, method_id, outcome, duration, error_message);
    INSERT INTO files VALUES (5, 1, 'tests/T.cs', 'abc');
    INSERT INTO code_metrics VALUES (1, 'object', 1, 80, 3, 1, 1, 9, 4), (2, 'member', 10, 90, 2, 1, 0, 3, 1);
    INSERT INTO coverage_gaps VALUES (1, 3, 10, 7);
    INSERT INTO test_smells VALUES (1, 10, 1, 'tests/T.cs', 's', 'S', 3, 1, 'T', 'X', 'm'),
        (2, NULL, 1, 'tests/T.cs', 's', 'S', 3, 1, 'T', NULL, 'm');
    INSERT INTO test_results VALUES (1, 1, 10, 'Passed', '00:00:01', NULL), (2, 1, 0, 'Passed', '00:00:01', NULL);
"""

VERSION_4 = f"""
    CREATE TABLE files (id, csharp_project_id, file_path);
    CREATE TABLE code_metrics (id, object_id, member_id, {METRICS});
    CREATE TABLE member_coverages (id, coverage_report_id, member_id, first_line);
    CREATE TABLE coverage_gaps (id, member_coverage_id, line_number);
    CREATE TABLE test_smells (id, member_id, object_id, {SMELL});
    CREATE TABLE test_results (id, test_run_id, method_id, outcome, duration, error_message);
    INSERT INTO files VALUES (5, 1, 'tests/T.cs');
    INSERT INTO code_metrics VALUES (1, 1, NULL, 80, 3, 1, 1, 9, 4), (2, NULL, 10, 90, 2, 1, 0, 3, 1);
    INSERT INTO member_coverages VALUES (4, 3, 10, 5);
    INSERT INTO coverage_gaps VALUES (1, 4, 7);
    INSERT INTO test_smells VALUES (1, 10, 1, 's', 'S', 3, 1, 'T', 'X', 'm'), (2, NULL, 1, 's', 'S', 3, 1, 'T', NULL, 'm');
    INSERT INTO test_results VALUES (1, 1, 10, 'Passed', '00:00:01', NULL), (2, 1, NULL, 'Passed', '00:00:01', NULL);
"""


@pytest.fixture(params=[VERSION_3, VERSION_4], ids=["version 3", "version 4"])
def conn(request):
    connection = sqlite3.connect(":memory:")
    connection.executescript(SHARED + request.param)
    yield connection
    connection.close()


def test_code_metrics_know_what_they_are_about(conn):
    metrics = load_code_metrics(conn)

    assert list(zip(metrics["entity_kind"], metrics["entity_id"])) == [("object", 1), ("member", 10)]
    assert _load_member_metrics(conn)[["source_member_id", "cyclomatic_complexity"]].values.tolist() == [[10, 2]]


def test_gaps_know_their_method_and_report(conn):
    gaps = get_coverage_gaps(conn)

    assert gaps.drop(columns="line_in_method").to_dict("records") == [
        {"id": 1, "coverage_report_id": 3, "member_id": 10, "line_number": 7}]


def test_smells_know_their_file(conn):
    assert load_test_smells(conn)["claimed_file_path"].tolist() == ["tests/T.cs", "tests/T.cs"]


def test_files_are_read_with_or_without_a_hash(conn):
    assert load_files(conn)[["file_id", "file_path"]].values.tolist() == [[5, "tests/T.cs"]]


def test_a_result_without_a_method_is_unattributed(conn):
    rows = []

    check_test_results(rows, "o/r", load_entities(conn), load_test_results(conn))

    assert next(r for r in rows if r["check"] == "test_results_unattributed")["numerator"] == 1


def test_attempt_that_never_ended_is_left_out():
    connection = sqlite3.connect(":memory:")
    connection.executescript("""
        CREATE TABLE generation_attempts (id, end_time);
        INSERT INTO generation_attempts VALUES (1, '2026-12-30 10:00:00'), (2, NULL);
    """)

    assert get_generation_attempts(connection)["id"].tolist() == [1]


MUTANT = "mutator_name, original_code, replacement"
MUTANTS_OF_VERSION_3 = f"""
    CREATE TABLE mutants (id, mutation_testing_report_id, member_id, stryker_mutant_id, {MUTANT}, status, status_reason,
        is_static, location);
    INSERT INTO mutants VALUES
        (1, 1, 10, '0', 'Boolean', 'a', 'b', 'Survived', '', 0, '{{"StartLineNumber":3,"EndLineNumber":3}}'),
        (2, 2, 10, '4', 'Boolean', 'a', 'b', 'Killed', '', 0, '{{"StartLineNumber":3,"EndLineNumber":3}}');
"""
MUTANTS_OF_VERSION_4 = f"""
    CREATE TABLE mutants (id, member_id, file_path, start_line, start_column, end_line, end_column, {MUTANT});
    CREATE TABLE mutant_results (id, mutation_testing_report_id, mutant_id, stryker_mutant_id, status, status_reason,
        is_static);
    INSERT INTO mutants VALUES (1, 10, '', 1, 4, 1, 5, 'Boolean', 'a', 'b');
    INSERT INTO mutant_results VALUES (1, 1, 1, '0', 'Survived', '', 0), (2, 2, 1, '4', 'Killed', '', 0);
"""


@pytest.mark.parametrize("mutants", [MUTANTS_OF_VERSION_3, MUTANTS_OF_VERSION_4], ids=["version 3", "version 4"])
def test_a_mutant_has_a_row_for_each_report(mutants):
    connection = sqlite3.connect(":memory:")
    connection.executescript(SHARED + mutants)

    rows = get_mutants(connection)
    counts = load_mutants(connection).set_index("mutation_testing_report_id")
    places = load_raw_mutant_locations(connection)

    assert rows[["member_id", "stryker_mutant_id", "status"]].values.tolist() == [
        [10, "0", "Survived"], [10, "4", "Killed"]]
    assert counts["survived"].to_dict() == {1: 1, 2: 0}
    assert places["claimed_start_line"].tolist() == [3, 3]
    assert load_mutant_operators(connection)["mutants"].tolist() == [1, 1]
