"""Read a folder that ``testmap export tables`` wrote.

Such a folder stands wherever a command takes databases or result files. Its tables are put into a database of their own for
each repository, in a temporary folder, so the same queries read both. What the tables hold is on the page
Docs/reference/tables.md.
"""

from __future__ import annotations

import atexit
import csv
import json
import shutil
import sqlite3
import sys
import tempfile
from functools import lru_cache
from pathlib import Path

INDEX_FILE = "export.json"
KIND = "testmap-tables"
VERSIONS = {1}

_SQL_TYPES = {"integer": "INTEGER", "boolean": "INTEGER", "real": "REAL", "text": "TEXT"}


def is_export(path: str | Path) -> bool:
    """Whether *path* is an exported folder."""
    return (Path(path) / INDEX_FILE).is_file()


def read_index(folder: str | Path) -> dict:
    """Return what ``export.json`` says. A version that this analysis doesn't know is refused."""
    path = Path(folder) / INDEX_FILE
    index = json.loads(path.read_text(encoding="utf-8"))
    if index.get("kind") != KIND:
        raise ValueError(f"{path} isn't from `testmap export tables`.")
    if index.get("version") not in VERSIONS:
        raise ValueError(
            f"{path} has version {index.get('version')} of the tables, and this analysis reads only "
            f"{', '.join(map(str, sorted(VERSIONS)))}. Use the analysis that belongs to the TestMap that wrote it."
        )
    return index


def result_files(folder: str | Path) -> list[Path]:
    """Return the result files of the experiments in an export."""
    results = read_index(folder)["results"]
    return [Path(folder) / results[name] for name in ("attempts", "generated_tests", "test_results") if name in results]


def databases(folder: str | Path) -> list[Path]:
    """Return a database for each repository of an export, as ``<owner>/<name>/<commit>/analysis.db``."""
    return list(_databases(Path(folder).resolve()))


@lru_cache(maxsize=None)
def _databases(folder: Path) -> tuple[Path, ...]:
    index = read_index(folder)
    root = Path(tempfile.mkdtemp(prefix="testmap-tables-"))
    atexit.register(shutil.rmtree, root, ignore_errors=True)

    paths = {x["repository"]: root / x["owner"] / x["name"] / x["commit"] / "analysis.db" for x in index["repositories"]}
    connections = {}
    try:
        for repository, path in paths.items():
            path.parent.mkdir(parents=True)
            connections[repository] = sqlite3.connect(path)
        for table in index["tables"]:
            _load(folder, table, connections)
        for connection in connections.values():
            connection.commit()
    finally:
        for connection in connections.values():
            connection.close()
    return tuple(sorted(paths.values()))


def _load(folder: Path, table: dict, connections: dict[str, sqlite3.Connection]) -> None:
    columns = {x["name"]: x for x in table["columns"]}
    definitions = ", ".join(
        f'"{name}" {_SQL_TYPES[x["type"]]}' + (" PRIMARY KEY" if name == "id" else "") for name, x in columns.items())
    for connection in connections.values():
        connection.execute(f'CREATE TABLE "{table["name"]}" ({definitions})')

    path = folder / table["file"]
    csv.field_size_limit(min(sys.maxsize, 2**31 - 1))
    count = 0
    with path.open(newline="", encoding="utf-8") as file:
        reader = csv.reader(file)
        names = next(reader)
        insert = f'INSERT INTO "{table["name"]}" ({", ".join(f"{chr(34)}{x}{chr(34)}" for x in names[1:])}) ' \
                 f'VALUES ({", ".join("?" for _ in names[1:])})'
        kinds = [columns[x] for x in names[1:]]
        for row in reader:
            connections[row[0]].execute(insert, [_value(folder, kind, cell) for kind, cell in zip(kinds, row[1:])])
            count += 1
    if count != table["rows"]:
        raise ValueError(f"{path} has {count} rows, and {INDEX_FILE} says {table['rows']}. The export isn't complete.")

    for name in columns:
        if name.endswith("_id") and columns[name]["type"] == "integer":
            for connection in connections.values():
                connection.execute(f'CREATE INDEX "{table["name"]}_{name}" ON "{table["name"]}" ("{name}")')


def _value(folder: Path, column: dict, cell: str) -> str | None:
    """SQLite turns the text of a number into one, because the column has that type."""
    if cell == "":
        return "" if column["type"] == "text" and not column["can_be_unknown"] else None
    return str(folder / cell) if column["is_file"] else cell
