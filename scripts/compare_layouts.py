"""Compare a small experiment before and after a change of the database's layout.

    python scripts/compare_layouts.py prepare <folder>          write the config of a run into the folder
    python scripts/compare_layouts.py model                     a stand-in for the model: free, and the same answer always
    python scripts/compare_layouts.py compare <before> <after>  the results and the databases of two such folders

Run `collect-tests` and `experiment` with the config of each folder, each from its own build of TestMap. The stand-in has to
run during both. Only what both layouts have is compared, without times, checksums and names of a run.
Two runs of the same build have to come out the same.
"""
import csv
import json
import re
import sqlite3
import sys
from collections.abc import Iterable
from functools import reduce
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PORT = 8099
ANSWER = "```csharp\n[Fact]\npublic void StandIn_AlwaysPasses()\n{\n    Assert.True(true);\n}\n```"
# These differ between two runs of the same build.
VARIES = re.compile(r"(_at|_at_utc|_time|_date|_uid|_hash|_sha256|_ms|duration|timestamp|run_id|seconds)$", re.IGNORECASE)

# And these inside a text, the more special ones first.
SLASH = r"[\\/]+"
UUID = r"(?<![0-9a-fA-F])[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}(?![0-9a-fA-F])"
DATE = r"\d{4}-\d{2}-\d{2}"
OF_CONTAINER = rf"\w*_[0-9a-f]{{12}}_{DATE}[._]\d{{2}}_\d{{2}}_\d{{2}}"
VARIES_IN_TEXT = [(re.compile(pattern), instead) for pattern, instead in [
    (rf"(\bcoverage{SLASH})(?:{UUID}|{OF_CONTAINER}){SLASH}(?:In{SLASH}[0-9a-f]{{12}}{SLASH})?", r"\1<run>/"),
    (OF_CONTAINER, "<run>"),
    (UUID, "<uuid>"),
    (r"(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])", "<sha256>"),
    (r"\btestmap=[^;\s\"]+", "testmap=<build>"),
    (r"\blayout=\d{14}_\w+", "layout=<layout>"),
    (r"\bTime Elapsed [\d:.]+", "Time Elapsed <time>"),
    # A time limit is a setting, and stays.
    (r"(?<!timed out )\bafter \d+(?:\.\d+)? (seconds?|ms|milliseconds?|minutes?)\b", r"after <time> \1"),
    (rf"(?<!\d){DATE}(?:[T ]\d{{2}}:\d{{2}}(?::\d{{2}}(?:\.\d+)?)?(?:Z|(?:[+-]|\\u002B)\d{{2}}:?\d{{2}})?)?(?!\d)", "<time>"),
    (r"(?<!\d)20\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])(?:[01]\d|2[0-3])[0-5]\d[0-5]\d(?!\d)", "<time>"),
    (r"(?<![\d:.])\d{2}:\d{2}:\d{2}(?:\.\d+)?(?![\d:])", "<time>"),
    (rf"(<time>{SLASH})\d{{2}}-\d{{2}}-\d{{2}}_", r"\1<time>_"),
]]
# The order in which tests end isn't fixed, and with it the ids of their results.
WITHOUT_ORDER = {"test_results": {"id"}}
WITHOUT_COLUMNS = {"results.csv": {"attempt_id"}}


def prepare(folder: str) -> None:
    work = Path(folder).resolve()
    work.mkdir(parents=True, exist_ok=True)
    config = json.loads((ROOT / "TestMap/Config/testmap-custom-model-experiment.json").read_text(encoding="utf-8-sig"))
    config["RuntimeConfig"]["FilePaths"] = {
        "TargetFilePath": str(ROOT / "TestMap/Data/example.yaml"), "LogsDirPath": str(work / "Logs"),
        "TempDirPath": str(work / "Temp"), "OutputDirPath": str(work / "Output")}
    config["AiProviderConfig"]["CustomOpenAi"].update(
        Model="stand-in", ApiKey="none", Endpoint=f"http://localhost:{PORT}/v1/")
    config["ExperimentConfig"].update(CandidateLimit=3, OutputPath=str(work / "results.csv"))
    (work / "config.json").write_text(json.dumps(config, indent=2), encoding="utf-8")
    print(work / "config.json")


class Model(BaseHTTPRequestHandler):
    def do_POST(self) -> None:
        asked = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        reply = {"id": "stand-in", "created": 0, "model": asked.get("model", "stand-in")}
        usage = {"prompt_tokens": 1, "completion_tokens": 1, "total_tokens": 2}
        message = {"role": "assistant", "content": ANSWER}
        if asked.get("stream"):
            chunk = reply | {"object": "chat.completion.chunk", "usage": usage,
                             "choices": [{"index": 0, "delta": message, "finish_reason": "stop"}]}
            body, kind = f"data: {json.dumps(chunk)}\n\ndata: [DONE]\n\n", "text/event-stream"
        else:
            body, kind = json.dumps(reply | {"object": "chat.completion", "usage": usage, "choices": [
                {"index": 0, "message": message, "finish_reason": "stop"}]}), "application/json"
        self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body.encode())))
        self.end_headers()
        self.wfile.write(body.encode())


def without(folder: str, row: Iterable) -> tuple:
    """The row without what differs between two runs: their folder, also where JSON doubled the backslashes, and times."""
    path = str(Path(folder).resolve())
    forms = (path.replace("\\", "\\\\"), path, path.replace("\\", "/"))

    def clean(text: str) -> str:
        text = reduce(lambda left, form: left.replace(form, ""), forms, text)
        return reduce(lambda left, rule: rule[0].sub(rule[1], left), VARIES_IN_TEXT, text)

    return tuple(clean(x) if isinstance(x, str) else x for x in row)


def tables(folder: str) -> dict[str, tuple[list[str], list[tuple]]]:
    found = list(Path(folder).resolve().glob("Output/**/analysis.db"))
    if len(found) != 1:
        sys.exit(f"{folder}: expected one analysis.db, found {len(found)}")
    print(f"{folder}: database {found[0].stat().st_size / 1e6:.1f} MB")
    with sqlite3.connect(f"{found[0].as_uri()}?mode=ro", uri=True) as con:
        names = [r[0] for r in con.execute(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite%' AND substr(name, 1, 2) <> '__'")]
        result = {}
        for name in names:
            cursor = con.execute(f'SELECT * FROM "{name}" ORDER BY 1')
            result[name] = ([c[0] for c in cursor.description], [without(folder, row) for row in cursor.fetchall()])
        return result


def results(folder: str) -> tuple[list[str], list[tuple]]:
    with open(Path(folder) / "results.csv", encoding="utf-8-sig", newline="") as file:
        head, *rows = csv.reader(file)
    return head, [without(folder, row) for row in rows]


def differences(name: str, before: tuple[list[str], list[tuple]], after: tuple[list[str], list[tuple]]) -> list[str]:
    ignored = WITHOUT_ORDER.get(name, set()) | WITHOUT_COLUMNS.get(name, set())
    columns = [c for c in before[0] if c in after[0] and c not in ignored and not VARIES.search(c)]
    if len(before[1]) != len(after[1]):
        return [f"{len(before[1])} rows before, {len(after[1])} after"]
    old, new = ([tuple(row[head.index(c)] for c in columns) for row in rows] for head, rows in (before, after))
    if name in WITHOUT_ORDER:
        old, new = sorted(old, key=repr), sorted(new, key=repr)
    return [column for i, column in enumerate(columns) if [r[i] for r in old] != [r[i] for r in new]]


def compare(before: str, after: str) -> None:
    old, new = tables(before), tables(after)
    old["results.csv"], new["results.csv"] = results(before), results(after)
    print("tables only before:", sorted(old.keys() - new.keys()), "only after:", sorted(new.keys() - old.keys()))
    different = {name: found for name in sorted(old.keys() & new.keys()) if (found := differences(name, old[name], new[name]))}
    for name, found in different.items():
        print(f"DIFFERENT {name}: {', '.join(found)}")
    print(f"{len(old.keys() & new.keys()) - len(different)} tables and files have the same rows, {len(different)} don't.")
    sys.exit(1 if different else 0)


if __name__ == "__main__":
    match sys.argv[1:]:
        case ["prepare", folder]:
            prepare(folder)
        case ["model"]:
            print(f"The stand-in answers on port {PORT}. Ctrl+C stops it.")
            ThreadingHTTPServer(("127.0.0.1", PORT), Model).serve_forever()
        case ["compare", before, after]:
            compare(before, after)
        case _:
            sys.exit(__doc__)
