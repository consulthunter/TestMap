"""Regressions for the SQLite/dataset review, including multi-run and empty cohorts."""
import sqlite3

import pandas as pd
import pytest

from analysis.build_evaluation_dataset import build_metric_diffs, build_mutation_operators, save_datasets
from analysis.build_evaluation_dataset import run as build_datasets
from analysis.audit_evaluation_data import audit_assertion_strength
from analysis.build_msr_datasets import _CsvAppender
from analysis.db import get_candidates, get_canonical_attempt_identities
from analysis.export_training_dataset import build_mapping_rows, build_pair_rows
from analysis.files import read_result_grains
from analysis.msr_frames import load_mappings
from analysis.normalize import build_candidate_summary, build_paired_comparison
from analysis.export_failure_cases import build_failure_cases
from tests.test_assertion_strength import result_row


def _attempt(aid, number=1, success=True, run="run-1", work="work-1", **extra):
    return dict(attempt_id=aid, generation_attempt_id=number, candidate_key="owner/repo|rev|target|10", lane="llm",
                producer="model", budget_mode="PassAt1RepairAt5", experiment_run_uid=run,
                resume_stable_key=work, attempt_number=number, validated_success=success,
                positive_impact=success, validated_evidence_positive=success,
                validated_low_impact=False, infrastructure_failure=False, **extra)


@pytest.mark.parametrize("identity", ["run", "work"])
def test_independent_repetitions_remain_separate(identity):
    args = {identity: "different"}
    attempts = pd.DataFrame([_attempt("a", success=False), _attempt("b", **args)])
    chains = build_candidate_summary(attempts)
    assert len(chains) == 2
    assert chains.any_positive_impact.mean() == .5
    cases = build_failure_cases(attempts, (), None)
    assert not cases.chain_succeeded.iloc[0]
    with pytest.raises(ValueError, match="run/work item"):
        build_paired_comparison(chains, "model")


def test_shuffled_fully_measured_vep_chain_keeps_terminal_components():
    attempts = pd.DataFrame([
        _attempt("a", success=False, cumulative_tokens=100, cumulative_input_tokens=80, cumulative_output_tokens=20),
        _attempt("b", number=2, cumulative_tokens=300, cumulative_input_tokens=240, cumulative_output_tokens=60),
    ])
    for frame in (attempts, attempts.iloc[::-1]):
        chain = build_candidate_summary(frame).iloc[0]
        assert chain.effective_tokens == 300
        assert chain.effective_input_tokens == 240
        assert chain.effective_output_tokens == 60
        assert chain.any_positive_impact
        assert not chain.first_attempt_positive_impact


def test_ambiguous_attempt_numbers_do_not_silently_select_a_cost():
    with pytest.raises(ValueError, match="unique"):
        build_candidate_summary(pd.DataFrame([_attempt("a"), _attempt("b")]))


@pytest.mark.parametrize("values,expected", [([None], None), ([False, None], None),
                                             ([True, None], True), ([False, False], False)])
def test_three_valued_chain_impact(values, expected):
    a = pd.DataFrame([_attempt(str(i), number=i + 1) for i in range(len(values))])
    a["positive_impact"] = pd.array(values, dtype="boolean")
    value = build_candidate_summary(a).any_positive_impact.iloc[0]
    assert pd.isna(value) if expected is None else value == expected


@pytest.fixture
def database(tmp_path):
    path = tmp_path / "analysis.db"
    con = sqlite3.connect(path)
    con.executescript("""
    CREATE TABLE projects(id INTEGER PRIMARY KEY,owner TEXT,repo_name TEXT,last_analyzed_commit TEXT);
    CREATE TABLE files(id INTEGER PRIMARY KEY,file_path TEXT);
    CREATE TABLE objects(id INTEGER PRIMARY KEY,file_id INTEGER,full_string TEXT);
    CREATE TABLE members(id INTEGER PRIMARY KEY,object_id INTEGER,name TEXT,full_string TEXT,start_line_number INTEGER,modifiers TEXT);
    CREATE TABLE source_test_mappings(id INTEGER PRIMARY KEY,project_id INTEGER,source_member_id INTEGER,test_member_id INTEGER,evidence_kind TEXT,is_grounded INTEGER,confidence REAL,access_path_strategy TEXT,path_length INTEGER,resolver_version TEXT);
    CREATE TABLE candidate_inventory(id INTEGER PRIMARY KEY,project_id INTEGER,source_member_id INTEGER,source_test_mapping_id INTEGER,metric_driven_score REAL,test_state TEXT,recommended_action TEXT);
    CREATE TABLE code_metrics(id INTEGER PRIMARY KEY,entity_id INTEGER,entity_type TEXT,cyclomatic_complexity INTEGER);
    CREATE TABLE test_smells(id INTEGER PRIMARY KEY,member_id INTEGER,smell_id TEXT);
    CREATE TABLE test_runs(id INTEGER PRIMARY KEY,project_id INTEGER);
    CREATE TABLE coverage_reports(id INTEGER PRIMARY KEY,project_id INTEGER,test_run_id INTEGER,has_usable_coverage INTEGER,line_counts_available INTEGER);
    CREATE TABLE member_coverages(id INTEGER PRIMARY KEY,member_id INTEGER,coverage_report_id INTEGER,line_rate REAL,lines_covered INTEGER,lines_valid INTEGER,line_counts_available INTEGER,attribution_status TEXT);
    CREATE TABLE coverage_gaps(id INTEGER PRIMARY KEY,member_id INTEGER,coverage_report_id INTEGER,line_number INTEGER);
    CREATE TABLE mutation_testing_reports(id INTEGER PRIMARY KEY,project_id INTEGER,test_run_id INTEGER,is_baseline INTEGER,scope_kind TEXT);
    CREATE TABLE mutants(id INTEGER PRIMARY KEY,member_id INTEGER,mutation_testing_report_id INTEGER,status TEXT,mutator_name TEXT,stryker_mutant_id TEXT);
    CREATE TABLE experiment_runs(id INTEGER PRIMARY KEY,project_id INTEGER,experiment_series_id TEXT,run_uid TEXT,resolved_commit TEXT);
    CREATE TABLE experiment_matrix_work_items(id INTEGER PRIMARY KEY,stable_key TEXT);
    CREATE TABLE candidate_methods(id INTEGER PRIMARY KEY,source_member_id INTEGER,existing_test_member_id INTEGER,experiment_run_id INTEGER);
    CREATE TABLE generation_attempts(id INTEGER PRIMARY KEY,candidate_method_id INTEGER,experiment_matrix_work_item_id INTEGER,attempt_number INTEGER);
    CREATE TABLE tool_attempts(id INTEGER PRIMARY KEY,experiment_run_id INTEGER,matrix_work_item_id INTEGER,attempt_number INTEGER,candidate_method_id INTEGER,targeted_baseline_id INTEGER,post_attempt_test_run_id INTEGER);
    CREATE TABLE generated_test_executions(id INTEGER PRIMARY KEY,generation_attempt_id INTEGER,baseline_test_run_id INTEGER,test_run_id INTEGER);
    INSERT INTO projects VALUES(1,'owner','repo','revision');
    INSERT INTO files VALUES(1,'src.cs'),(2,'test.cs');
    INSERT INTO objects VALUES(1,1,'source'),(2,2,'tests');
    INSERT INTO members VALUES(10,1,'Source','void Source()',1,'public'),(20,2,'Test','void Test()',1,'public');
    INSERT INTO source_test_mappings VALUES(1,1,10,20,'Direct',1,1,'Direct',1,'v1');
    INSERT INTO candidate_inventory VALUES(1,1,10,1,1,'HasTests','Expand');
    INSERT INTO code_metrics VALUES(1,10,'Member',2);
    INSERT INTO test_runs VALUES(1,1),(2,1);
    INSERT INTO coverage_reports VALUES(1,1,1,1,1),(2,1,2,1,1);
    INSERT INTO member_coverages VALUES(1,10,1,.5,5,10,1,'Mapped'),(2,10,2,1,10,10,1,'Mapped');
    INSERT INTO coverage_gaps VALUES(1,10,1,5),(2,10,1,6);
    INSERT INTO mutation_testing_reports VALUES(1,1,1,1,'Solution'),(2,1,2,0,'SourceProject');
    INSERT INTO mutants VALUES(1,10,1,'Killed','Boolean','a'),(2,10,1,'Survived','Boolean','b'),(3,10,2,'Killed','Boolean','a'),(4,10,2,'Killed','Boolean','b');
    INSERT INTO experiment_runs VALUES(1,1,'series','run','revision');
    INSERT INTO experiment_matrix_work_items VALUES(1,'work');
    INSERT INTO candidate_methods VALUES(1,10,20,1);
    INSERT INTO tool_attempts VALUES(1,1,1,1,1,1,2);
    """)
    con.commit()
    yield path, con
    con.close()


def test_a_database_without_repeated_project_ids_gives_the_same_rows(database):
    """Since version 4 only ``projects`` has the project's id and the commit of a run."""
    _, con = database
    con.executescript("""
    INSERT INTO generation_attempts VALUES(1,1,1,1);
    ALTER TABLE candidate_methods ADD COLUMN candidate_inventory_id INTEGER;
    INSERT INTO candidate_methods VALUES(2,10,20,1,NULL);
    UPDATE candidate_methods SET candidate_inventory_id=1 WHERE id=1;
    ALTER TABLE projects ADD COLUMN resolved_commit TEXT;
    UPDATE projects SET resolved_commit='revision';
    ALTER TABLE projects ADD COLUMN web_url TEXT;
    ALTER TABLE projects ADD COLUMN directory_path TEXT;
    """)
    readers = [build_mapping_rows, build_pair_rows, get_canonical_attempt_identities, get_candidates]
    before = [read(con) for read in readers]
    for table in ("source_test_mappings", "candidate_inventory", "test_runs", "coverage_reports",
                  "mutation_testing_reports", "experiment_runs"):
        con.execute(f"ALTER TABLE {table} DROP COLUMN project_id")
    con.execute("ALTER TABLE experiment_runs DROP COLUMN resolved_commit")
    after = [read(con) for read in readers]
    for old, new in zip(before, after):
        assert len(old) > 0
        pd.testing.assert_frame_equal(old, new)
    assert before[0].project_id.tolist() == [1]
    assert before[3].repo_name.isna().tolist() == [False, True]


@pytest.mark.parametrize("change", ["member", "report", "attribution", "legacy"])
def test_gap_diff_requires_measured_post_coverage(database, change):
    path, con = database
    if change == "member":
        con.execute("UPDATE member_coverages SET line_counts_available=0 WHERE coverage_report_id=2")
    elif change == "report":
        con.execute("UPDATE coverage_reports SET has_usable_coverage=0 WHERE id=2")
    elif change == "attribution":
        con.execute("UPDATE member_coverages SET attribution_status='Ambiguous' WHERE coverage_report_id=2")
    else:
        con.execute("ALTER TABLE member_coverages DROP COLUMN line_counts_available")
    con.commit()
    row = build_metric_diffs([str(path)]).iloc[0]
    assert pd.isna(row.lines_closed)
    assert row.mutants_newly_killed == 1


def test_valid_gap_diff(database):
    path, _ = database
    assert build_metric_diffs([str(path)]).lines_closed.iloc[0] == 2


def _make_version_4(con):
    """The same measurements, but the attempt's code has three lines more above the method, and other numbers."""
    con.executescript("""
    ALTER TABLE members ADD COLUMN signature TEXT;
    ALTER TABLE members ADD COLUMN origin_kind TEXT DEFAULT 'Baseline';
    ALTER TABLE members ADD COLUMN origin_attempt_id INTEGER;
    UPDATE members SET signature = name;
    DROP TABLE mutants;
    CREATE TABLE mutants(id INTEGER PRIMARY KEY,member_id INTEGER,file_path TEXT,start_line INTEGER,start_column INTEGER,
        end_line INTEGER,end_column INTEGER,mutator_name TEXT,original_code TEXT,replacement TEXT);
    CREATE TABLE mutant_results(id INTEGER PRIMARY KEY,mutation_testing_report_id INTEGER,mutant_id INTEGER,
        stryker_mutant_id TEXT,status TEXT,status_reason TEXT,is_static INTEGER);
    INSERT INTO mutants VALUES(1,10,'',1,1,1,2,'Boolean','a','b'),(2,10,'',2,1,2,2,'Boolean','c','d');
    INSERT INTO mutant_results VALUES(1,1,1,'0','Killed','',0),(2,1,2,'1','Survived','',0),
        (3,2,1,'1','Killed','',0),(4,2,2,'2','Survived','',0);
    DROP TABLE coverage_gaps;
    CREATE TABLE coverage_gaps(id INTEGER PRIMARY KEY,member_coverage_id INTEGER,line_number INTEGER);
    ALTER TABLE member_coverages ADD COLUMN first_line INTEGER;
    UPDATE member_coverages SET first_line = CASE coverage_report_id WHEN 1 THEN 4 ELSE 7 END;
    INSERT INTO coverage_gaps VALUES(1,1,5),(2,1,6),(3,2,9);
    """)
    con.commit()


def test_code_above_the_method_changes_neither_newly_killed_nor_closed(database):
    path, con = database
    _make_version_4(con)

    row = build_metric_diffs([str(path)]).iloc[0]

    # Number 1 was a survivor before and is another mutant after. The gap on line 9 is the one that was on line 6.
    assert row.mutants_newly_killed == 0
    assert row.lines_closed == 1
    con.execute("UPDATE mutant_results SET status='Killed' WHERE id=4")
    con.commit()
    assert build_metric_diffs([str(path)]).iloc[0].mutants_newly_killed == 1


def test_a_target_that_the_attempt_changed_has_a_score_but_no_differences(database):
    path, con = database
    _make_version_4(con)
    con.executescript("""
    INSERT INTO members(id,object_id,name,signature,origin_kind,origin_attempt_id)
        VALUES(30,1,'Source','Source','ToolAttempt',1),(31,1,'Source','Source','ToolAttempt',2);
    INSERT INTO mutants VALUES(3,30,'',1,1,1,2,'Boolean','a','b');
    UPDATE mutant_results SET mutant_id=3 WHERE id=3;
    DELETE FROM mutant_results WHERE id=4;
    """)
    con.commit()

    row = build_metric_diffs([str(path)]).iloc[0]

    assert pd.isna(row.mutants_newly_killed) and pd.isna(row.lines_closed)
    assert (row.method_mutation_score_before, row.method_mutation_score_after) == (50, 100)
    assert row.method_mutants_after == 1


def test_method_mutation_score_before_after_delta(database):
    path, _ = database
    row = build_metric_diffs([str(path)]).iloc[0]
    assert row.method_mutation_score_before == 50
    assert row.method_mutation_score_after == 100
    assert row.method_mutation_score_delta == 50
    assert row.method_mutants_before == 2
    assert row.method_mutants_after == 2


def test_method_mutation_score_counts_only_the_target_members_valid_mutants(database):
    path, con = database
    con.executescript("""
    ALTER TABLE mutants ADD COLUMN is_static INTEGER DEFAULT 0;
    INSERT INTO members VALUES(11,1,'Other','void Other()',20,'public');
    INSERT INTO mutants VALUES
        (5,10,2,'NoCoverage','Boolean','c',0),
        (6,10,2,'CompileError','Boolean','d',0),
        (7,10,2,'Ignored','Boolean','e',0),
        (8,10,2,'Survived','Boolean','f',1),
        (9,11,2,'Survived','Boolean','g',0);
    """)
    con.commit()
    row = build_metric_diffs([str(path)]).iloc[0]
    # Run 2: a, b killed + c no coverage; compile error, ignored, static and other-member excluded.
    assert row.method_mutants_after == 3
    assert row.method_mutation_score_after == pytest.approx(200 / 3)
    assert row.method_mutation_score_delta == pytest.approx(200 / 3 - 50)


def test_method_mutation_score_is_missing_when_post_run_did_not_mutate_member(database):
    path, con = database
    con.execute("DELETE FROM mutants WHERE mutation_testing_report_id=2")
    con.commit()
    row = build_metric_diffs([str(path)]).iloc[0]
    assert row.method_mutation_score_before == 50
    assert pd.isna(row.method_mutation_score_after)
    assert pd.isna(row.method_mutation_score_delta)
    assert pd.isna(row.method_mutants_after)


def test_gap_diff_ignores_unusable_report_in_same_test_run(database):
    path, con = database
    con.executescript("""
    INSERT INTO coverage_reports VALUES(3,1,1,0,0);
    INSERT INTO member_coverages VALUES(3,10,3,0,0,10,0,'Mapped');
    INSERT INTO coverage_gaps VALUES(3,10,3,100);
    """)
    con.commit()
    assert build_metric_diffs([str(path)]).lines_closed.iloc[0] == 2


@pytest.mark.parametrize("rate,status", [(.5, "Measured"), (.7, "ConflictingObservations")])
def test_training_duplicate_coverage_does_not_duplicate_mapping(database, rate, status):
    _, con = database
    con.execute("INSERT INTO member_coverages VALUES(3,10,1,?,5,10,1,'Mapped')", (rate,))
    out = build_mapping_rows(con)
    assert len(out) == 1
    assert out.mapping_id.is_unique
    assert out.coverage_observation_status.iloc[0] == status
    if status == "ConflictingObservations":
        assert pd.isna(out.source_coverage.iloc[0])
        assert pd.isna(out.coverage_gap_count.iloc[0])


def test_training_uses_initial_run_not_post_attempt_reports(database):
    _, con = database
    row = build_mapping_rows(con).iloc[0]
    assert row.source_coverage == .5
    assert row.coverage_gap_count == 2
    assert row.mutation_score == 50
    assert row.killed_mutant_count == row.survived_mutant_count == 1
    assert row.coverage_report_id == row.mutation_report_id == 1
    assert row.coverage_test_run_id == row.mutation_test_run_id == 1
    con.execute("INSERT INTO mutants VALUES(5,10,2,'Killed','Boolean','c')")
    assert build_mapping_rows(con).iloc[0].mutation_score == 50


def test_training_reads_the_tables_of_version_4(database):
    _, con = database
    expected = build_mapping_rows(con).iloc[0]
    con.executescript("""
    ALTER TABLE code_metrics ADD COLUMN object_id INTEGER;
    ALTER TABLE code_metrics DROP COLUMN entity_type;
    ALTER TABLE code_metrics RENAME COLUMN entity_id TO member_id;
    ALTER TABLE coverage_gaps ADD COLUMN member_coverage_id INTEGER;
    UPDATE coverage_gaps SET member_coverage_id = 1;
    ALTER TABLE coverage_gaps DROP COLUMN member_id;
    ALTER TABLE coverage_gaps DROP COLUMN coverage_report_id;
    ALTER TABLE member_coverages ADD COLUMN first_line INTEGER;
    INSERT INTO coverage_gaps VALUES(3,100,2);
    """)
    row = build_mapping_rows(con).iloc[0]
    assert row.coverage_gap_count == expected.coverage_gap_count == 2
    assert row.source_complexity == expected.source_complexity == 2


def test_training_does_not_substitute_targeted_baseline(database):
    _, con = database
    con.execute("UPDATE mutation_testing_reports SET scope_kind='SourceProject' WHERE id=1")
    row = build_mapping_rows(con).iloc[0]
    assert pd.isna(row.mutation_score)
    assert pd.isna(row.mutation_report_id)


@pytest.mark.parametrize("table,column,metric", [
    ("member_coverages", "coverage_report_id", "source_coverage"),
    ("coverage_gaps", "coverage_report_id", "coverage_gap_count"),
    ("mutants", "mutation_testing_report_id", "mutation_score"),
])
def test_training_does_not_pool_unattributed_measurements(database, table, column, metric):
    _, con = database
    con.execute(f'ALTER TABLE "{table}" DROP COLUMN "{column}"')
    row = build_mapping_rows(con).iloc[0]
    assert pd.isna(row[metric])


def test_optional_outputs_do_not_survive_a_new_cohort(tmp_path):
    optional = ["generated_tests.csv", "tool_generated_test_links.csv", "mutation_operators.csv",
                "evaluation_repository_families.csv"]
    for name in optional:
        pd.DataFrame([{"attempt_id": "old"}]).to_csv(tmp_path / name, index=False)
    save_datasets(pd.DataFrame([{"attempt_id": "new"}]), pd.DataFrame(), pd.DataFrame(),
                  pd.DataFrame(), {}, tmp_path)
    assert all(not (tmp_path / name).exists() for name in optional)


def test_empty_result_children_are_valid(tmp_path):
    path = tmp_path / "results.csv"
    pd.DataFrame([result_row()]).to_csv(path, index=False)
    for suffix in ("generated-tests", "test-results"):
        pd.DataFrame(columns=result_row()).to_csv(tmp_path / f"results-{suffix}.csv", index=False)
    attempts, generated, tests = read_result_grains([str(path)])
    assert len(attempts) == 1
    assert generated.empty and tests.empty


def test_failed_cohort_with_empty_children_builds_and_audits(tmp_path):
    path = tmp_path / "results.csv"
    row = result_row(
        outcome_classification="ValidationFailed", generated_test_member_id=None,
        assertion_count=None, assertion_strength=None, assertion_kinds=None,
        assertion_basis=None, assertion_strength_rules=None,
    )
    pd.DataFrame([row]).to_csv(path, index=False)
    for suffix in ("generated-tests", "test-results"):
        pd.DataFrame(columns=row).to_csv(tmp_path / f"results-{suffix}.csv", index=False)
    output = tmp_path / "built"
    build_datasets([str(path)], (), None, str(output))
    attempts = pd.read_csv(output / "evaluation_attempts.csv")
    assert len(attempts) == 1
    assert not attempts.positive_impact.iloc[0]
    assert attempts.assertion_count.isna().all()
    assert audit_assertion_strength(attempts, pd.DataFrame()) == []


def test_blank_schema_on_nonempty_row_still_fails(tmp_path):
    path = tmp_path / "results.csv"
    pd.DataFrame([{"results_schema_version": None, "row_kind": "attempt", "attempt_id": "a"}]).to_csv(path, index=False)
    with pytest.raises(ValueError, match="schema_version"):
        read_result_grains([str(path)])


@pytest.mark.parametrize("legacy_first", [True, False])
def test_msr_mapping_schema_is_stable_across_versions(database, tmp_path, legacy_first):
    _, con = database
    legacy = load_mappings(con)
    con.executescript("CREATE TABLE source_test_mapping_trace_steps(source_test_mapping_id INTEGER); INSERT INTO source_test_mapping_trace_steps VALUES(1);")
    current = load_mappings(con)
    assert list(legacy.columns) == list(current.columns)
    assert pd.isna(legacy.trace_steps.iloc[0])
    appender = _CsvAppender(tmp_path / "mappings.csv")
    for frame in ([legacy, current] if legacy_first else [current, legacy]):
        appender.append(frame[frame.columns[::-1]] if frame is current else frame)
    read = pd.read_csv(tmp_path / "mappings.csv")
    assert len(read) == 2
    assert read.trace_steps.dropna().tolist() == [1]


def test_msr_rejects_schema_drift_before_appending(tmp_path):
    path = tmp_path / "frame.csv"
    appender = _CsvAppender(path)
    appender.append(pd.DataFrame([{"a": 1}]))
    with pytest.raises(ValueError, match="Inconsistent columns"):
        appender.append(pd.DataFrame([{"a": 2, "b": 3}]))
    assert pd.read_csv(path).a.tolist() == [1]


def test_mutation_profile_preserves_owner_revision_and_report(database, tmp_path):
    path, con = database
    other = tmp_path / "other.db"
    dest = sqlite3.connect(other)
    con.backup(dest)
    dest.execute("UPDATE projects SET owner='another',last_analyzed_commit='otherrev'")
    dest.commit()
    dest.close()
    profiles = build_mutation_operators([str(path), str(other)])
    assert set(profiles.repository_key) == {"owner/repo|revision", "another/repo|otherrev"}
    assert profiles.mutation_testing_report_id.tolist() == [1, 1]
    assert profiles._source_db.nunique() == 2
    assert profiles.Killed.tolist() == [1, 1]


def test_mutation_profile_handles_blank_additive_provenance(database):
    path, con = database
    con.executescript("""
    ALTER TABLE projects ADD COLUMN repository_identity TEXT DEFAULT '';
    ALTER TABLE projects ADD COLUMN resolved_commit TEXT DEFAULT '';
    """)
    con.commit()
    assert build_mutation_operators([str(path)]).repository_key.tolist() == ["owner/repo|revision"]


def test_mapping_readers_know_both_versions(database):
    """A version 3 link keeps its own name for how it was found, and was never compared with Stryker."""
    _, con = database
    readers = [build_mapping_rows, build_pair_rows, load_mappings]
    for read in readers:
        row = read(con).iloc[0]
        assert row.link_kind == "Direct"
        assert pd.isna(row.stryker_agrees) and pd.isna(row.mutants_reached)

    con.executescript("""
    ALTER TABLE source_test_mappings DROP COLUMN evidence_kind;
    ALTER TABLE source_test_mappings DROP COLUMN is_grounded;
    ALTER TABLE source_test_mappings DROP COLUMN confidence;
    ALTER TABLE source_test_mappings ADD COLUMN link_kind TEXT;
    ALTER TABLE source_test_mappings ADD COLUMN stryker_agrees INTEGER;
    ALTER TABLE source_test_mappings ADD COLUMN mutants_reached REAL;
    UPDATE source_test_mappings SET link_kind='Possible', stryker_agrees=1, mutants_reached=0.5;
    """)
    for read in readers:
        row = read(con).iloc[0]
        assert (row.link_kind, row.stryker_agrees, row.mutants_reached) == ("Possible", 1, 0.5)


@pytest.mark.parametrize("versioned", [True, False])
def test_mapping_readers_keep_only_baseline_tests(database, versioned):
    """Attempt-time mappings persist beside the baseline ones; the readers keep the repo's own tests."""
    _, con = database
    con.executescript("""
    INSERT INTO members VALUES(21,2,'GeneratedTest','void GeneratedTest()',5,'public');
    INSERT INTO source_test_mappings VALUES(2,1,10,21,'Direct',1,1,'Direct',1,'v1');
    """)
    if versioned:
        con.executescript("""
        ALTER TABLE members ADD COLUMN origin_kind TEXT NOT NULL DEFAULT 'Baseline';
        UPDATE members SET origin_kind = 'ToolAttempt' WHERE id = 21;
        """)
    con.commit()
    expected = [20] if versioned else [20, 21]
    assert sorted(build_mapping_rows(con).test_member_id) == expected
    assert sorted(build_pair_rows(con).test_member_id) == expected
    assert sorted(load_mappings(con).test_member_id) == expected
