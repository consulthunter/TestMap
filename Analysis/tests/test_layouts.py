"""The readers give the same rows for a version 3 database and for one of version 4, which keeps each fact once."""

from __future__ import annotations

import sqlite3

import pytest

from analysis.candidate_paths import _load_member_metrics
from analysis.db import (
    get_attempt_artifacts, get_attempts, get_candidate_methods, get_coverage_gaps, get_existing_tests_by_source_member,
    get_mutants,
)
from analysis.export_training_dataset import build_candidate_rows, build_mapping_rows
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


ATTEMPTS_OF_VERSION_3 = """
    CREATE TABLE generation_attempts (id, candidate_method_id, experiment_matrix_work_item_id, attempt_number, end_time,
        patch_json, modified_file_path, modified_file_contents);
    CREATE TABLE generated_test_executions (generation_attempt_id, baseline_test_run_id, test_run_id,
        generated_test_code);
    CREATE TABLE generation_steps (generation_attempt_id, step_order, prompt);
    CREATE TABLE tool_attempts (id, experiment_run_id, matrix_work_item_id, candidate_method_id, attempt_number,
        targeted_baseline_id, post_attempt_test_run_id);
    INSERT INTO generation_attempts VALUES (1, 5, 7, 1, '2026-12-30 10:00', NULL, 'T.cs', 'class T'),
        (2, 5, 7, 2, NULL, NULL, NULL, NULL);
    INSERT INTO generated_test_executions VALUES (1, 20, 21, '[Fact]');
    INSERT INTO generation_steps VALUES (1, 10, 'all of it'), (1, 1, 'first'), (1, 11, '');
    INSERT INTO tool_attempts VALUES (1, 3, 8, 5, 1, 20, 22);
"""
ATTEMPTS_OF_VERSION_4 = """
    CREATE TABLE attempts (id, kind, candidate_method_id, experiment_matrix_work_item_id, attempt_number, ended_at,
        baseline_test_run_id, test_run_id, answer, modified_file_path, modified_file_contents);
    CREATE TABLE attempt_steps (attempt_id, step_order, prompt);
    INSERT INTO attempts VALUES
        (1, 'Model', 5, 7, 1, '2026-12-30 10:00', 20, 21, '[Fact]', 'T.cs', 'class T'),
        (2, 'Model', 5, 7, 2, NULL, NULL, NULL, NULL, NULL, NULL),
        (3, 'Agent', 5, 8, 1, '2026-12-30 11:00', 20, 22, NULL, NULL, NULL);
    INSERT INTO attempt_steps VALUES (1, 10, 'all of it'), (1, 1, 'first'), (3, 1, 'the task'), (3, 2, 'ls');
"""


@pytest.mark.parametrize("layout,agent", [(ATTEMPTS_OF_VERSION_3, 1), (ATTEMPTS_OF_VERSION_4, 3)])
def test_attempts_of_both_layouts_read_the_same(layout, agent):
    """The one that never ended is left out. Version 3 numbers the attempts of agents on their own."""
    connection = sqlite3.connect(":memory:")
    connection.executescript(layout + """
        CREATE TABLE candidate_methods (id, experiment_run_id);
        INSERT INTO candidate_methods VALUES (5, 3);
        CREATE TABLE test_runs (id, log_path);
        INSERT INTO test_runs VALUES (21, 'model.log'), (22, 'agent.log');
    """)

    assert get_attempts(connection).values.tolist() == [
        ["llm", 1, 5, 3, 7, 1, 20, 21], ["agentic", agent, 5, 3, 8, 1, 20, 22]]
    artifacts = get_attempt_artifacts(connection)
    assert artifacts.astype(object).where(artifacts.notna(), None).values.tolist() == [
        ["llm", 1, "all of it", "[Fact]", "T.cs", "class T", "model.log"],
        ["agentic", agent, None, None, None, None, "agent.log"]]


SELECTED = "source_member_id, existing_test_member_id, source_method_name, source_method_signature, " \
           "initial_coverage, metric_driven_score, test_state, recommended_action"
SELECTION = f"id, {SELECTED}, source_test_mapping_id, complexity_score, access_path_strategy, context_evidence_kind"
SELECTIONS_OF_VERSION_3 = f"""
    CREATE TABLE candidate_inventory (project_id, {SELECTION});
    CREATE TABLE candidate_methods (id, experiment_run_id, candidate_inventory_id, {SELECTED});
    INSERT INTO candidate_inventory VALUES (1, 4, 10, 20, 'Run', 'void Run()', 0.5, 9, 'Tested', 'Extend', 1, 3, 'Direct',
        'Direct'), (1, 6, 11, 20, 'Other', 'void Other()', 0.5, 2, 'Untested', 'Skip', 1, 3, 'Direct', 'Direct');
    INSERT INTO candidate_methods VALUES (5, 2, 4, 10, 20, 'Run', 'void Run()', 0.5, 9, 'Tested', 'Extend');
"""
SELECTIONS_OF_VERSION_4 = f"""
    CREATE TABLE candidate_inventory (experiment_run_id, {SELECTION});
    CREATE TABLE candidate_methods (id, experiment_run_id, candidate_inventory_id);
    INSERT INTO candidate_inventory VALUES
        (NULL, 1, 10, 20, 'Run', 'void Run()', 0.5, 7, 'Old', 'Old', 1, 3, 'Direct', 'Direct'),
        (1, 3, 10, 20, 'Run', 'void Run()', 0.5, 8, 'Old', 'Old', 1, 3, 'Direct', 'Direct'),
        (2, 4, 10, 20, 'Run', 'void Run()', 0.5, 9, 'Tested', 'Extend', 1, 3, 'Direct', 'Direct'),
        (2, 6, 11, 20, 'Other', 'void Other()', 0.5, 2, 'Untested', 'Skip', 1, 3, 'Direct', 'Direct');
    INSERT INTO candidate_methods VALUES (5, 2, 4);
"""


@pytest.mark.parametrize(("layout", "task"), [(SELECTIONS_OF_VERSION_3, "objective"), (SELECTIONS_OF_VERSION_4, "task")],
                         ids=["version 3", "version 4"])
def test_selections_of_both_layouts_read_the_same(layout, task):
    """Version 4 keeps the selection of each experiment. A link is still one row, with what the newest one says.

    A method without a test of its own can borrow the example of another method, which says nothing about that link.
    """
    connection = sqlite3.connect(":memory:")
    connection.executescript(layout + f"""
        CREATE TABLE projects (id, owner, repo_name, last_analyzed_commit);
        CREATE TABLE experiment_runs (id, {task});
        CREATE TABLE files (id, file_path);
        CREATE TABLE objects (id, file_id, full_string);
        CREATE TABLE members (id, object_id, name, full_string, start_line_number, modifiers);
        CREATE TABLE source_test_mappings (id, project_id, source_member_id, test_member_id, link_kind, stryker_agrees,
            mutants_reached, access_path_strategy, path_length);
        CREATE TABLE code_metrics (id, member_id, object_id, cyclomatic_complexity);
        CREATE TABLE test_smells (id, member_id, smell_id);
        CREATE TABLE mutants (id, member_id, status);
        INSERT INTO projects VALUES (1, 'owner', 'repo', 'abc');
        INSERT INTO experiment_runs VALUES (1, 'Expand'), (2, 'Expand');
        INSERT INTO files VALUES (5, 'T.cs');
        INSERT INTO objects VALUES (1, 5, 'class T');
        INSERT INTO members VALUES (10, 1, 'Run', '', 1, ''), (20, 1, 'Run_Works', '', 5, '');
        INSERT INTO source_test_mappings VALUES (1, 1, 10, 20, 'Direct', NULL, NULL, 'Direct', 1);
    """)

    assert get_candidate_methods(connection).values.tolist() == [[5, 10, 20]]
    assert get_existing_tests_by_source_member(connection).values.tolist()[0] == [10, "class T", "T.cs"]
    chosen = build_candidate_rows(connection)
    columns = ["repo_name", "source_method_name", "initial_coverage", "metric_driven_score", "test_state",
               "source_complexity", "task", "has_mapped_test"]
    assert chosen[columns].values.tolist() == [["repo", "Run", 0.5, 9, "Tested", 3, "Expand", 1]]
    links = build_mapping_rows(connection)
    assert links[["mapping_id", "metric_driven_score", "test_state"]].values.tolist() == [[1, 9, "Tested"]]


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
