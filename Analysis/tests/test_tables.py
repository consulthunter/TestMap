"""An exported folder gives the same rows as the databases that it was written from."""

from __future__ import annotations

import json

import pytest

from analysis import tables
from analysis.db import connect, get_attempts
from analysis.files import find_databases, read_result_grains
from analysis.msr_frames import find_databases as find_msr_databases

CODE = 'void A()\r\n{\n    Say("a, b");\n}'


def column(name: str, kind: str = "integer", can_be_unknown: bool = False, is_file: bool = False) -> dict:
    return {"name": name, "type": kind, "can_be_unknown": can_be_unknown, "is_file": is_file}


@pytest.fixture
def export(tmp_path):
    """Two repositories. An id repeats in the second one, and every kind of value is there."""
    content = {
        "test_runs": ([column("id"), column("success", "boolean"), column("mutation_score", "real", True),
                       column("note", "text"), column("log_path", "text", True, True)],
                      ['Shop/one@c1,1,1,0.1,"void A()\r\n{\n    Say(""a, b"");\n}",files/1.log',
                       "Shop/two@c2,1,0,,,"]),
        "candidate_methods": ([column("id"), column("experiment_run_id")], ["Shop/one@c1,7,1"]),
        "attempts": ([column("id"), column("kind", "text"), column("candidate_method_id"),
                      column("experiment_matrix_work_item_id", can_be_unknown=True), column("attempt_number"),
                      column("baseline_test_run_id", can_be_unknown=True), column("test_run_id", can_be_unknown=True),
                      column("answer", "text", True), column("modified_file_path", "text", True),
                      column("modified_file_contents", "text", True), column("ended_at", "text", True)],
                     ["Shop/one@c1,3,Agent,7,2,1,1,,,,,2027-01-01", "Shop/one@c1,4,Model,7,2,1,1,,,,,"]),
    }
    folder = tmp_path / "exported"
    (folder / "tables").mkdir(parents=True)
    (folder / "results").mkdir()
    index = {
        "kind": tables.KIND, "version": 1,
        "repositories": [{"repository": "Shop/one@c1", "owner": "Shop", "name": "one", "commit": "c1"},
                         {"repository": "Shop/two@c2", "owner": "Shop", "name": "two", "commit": "c2"}],
        "results": {"attempts": "results/r.csv", "project_validation": "results/project-validation.csv"},
        "tables": [],
    }
    for name, (columns, rows) in content.items():
        header = ",".join(["repository", *(x["name"] for x in columns)])
        (folder / "tables" / f"{name}.csv").write_text("\n".join([header, *rows]) + "\n", encoding="utf-8", newline="")
        index["tables"].append({"name": name, "file": f"tables/{name}.csv", "rows": len(rows), "columns": columns})
    (folder / "results" / "r.csv").write_text(
        "results_schema_version,row_kind,attempt_id,tool_artifact_path\n"
        "5.4,attempt,a,files/Shop/one\n5.4,attempt,b,\n", encoding="utf-8")
    (folder / "results" / "project-validation.csv").write_text("URL\n", encoding="utf-8")
    write(folder, index)
    return folder


def write(folder, index):
    (folder / tables.INDEX_FILE).write_text(json.dumps(index), encoding="utf-8")


def change(folder, **values):
    write(folder, {**json.loads((folder / tables.INDEX_FILE).read_text(encoding="utf-8")), **values})


@pytest.mark.parametrize("find", [find_databases, find_msr_databases])
def test_an_export_stands_for_a_database_of_each_repository(export, find):
    found = find([str(export)])

    assert [path.parts[-4:] for path in found] == [
        ("Shop", "one", "c1", "analysis.db"), ("Shop", "two", "c2", "analysis.db")]
    assert list(export.rglob("*.db")) == []


def test_every_value_comes_back(export):
    one, two = find_databases([str(export)])

    with connect(one) as conn:
        assert tuple(conn.execute("SELECT * FROM test_runs").fetchone()) == (
            1, 1, 0.1, CODE, str(export.resolve() / "files" / "1.log"))
        attempts = get_attempts(conn)
    # The attempt that never ended is left out, which needs an empty cell to be unknown and not a text.
    assert attempts[["lane", "id", "experiment_run_id"]].values.tolist() == [["agentic", 3, 1]]
    with connect(two) as conn:
        assert tuple(conn.execute("SELECT * FROM test_runs").fetchone()) == (1, 0, None, "", None)
        assert conn.execute("SELECT COUNT(*) FROM attempts").fetchone()[0] == 0


def test_the_results_are_read_and_name_the_folders_of_the_export(export):
    attempts, generated, tests = read_result_grains([str(export)])

    assert attempts["attempt_id"].tolist() == ["a", "b"]
    assert attempts["tool_artifact_path"][0] == str(export / "files/Shop/one")
    assert attempts["tool_artifact_path"].isna().tolist() == [False, True]
    assert generated.empty and tests.empty


@pytest.mark.parametrize("values, message", [
    ({"version": 2}, "has version 2 of the tables, and this analysis reads only 1"),
    ({"kind": "other"}, "isn't from `testmap export tables`"),
])
def test_what_it_does_not_know_is_refused(export, values, message):
    change(export, **values)

    with pytest.raises(ValueError, match=message):
        find_databases([str(export)])


def test_a_table_that_lost_rows_is_refused(export):
    path = export / "tables" / "candidate_methods.csv"
    path.write_text("repository,id,experiment_run_id\n", encoding="utf-8")

    with pytest.raises(ValueError, match="has 0 rows, and export.json says 1"):
        find_databases([str(export)])
