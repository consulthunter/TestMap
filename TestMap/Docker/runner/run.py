"""Runs one step of a plan that TestMap wrote, and writes down how it went.

    python3 run.py <step> [<name of a command> ...]

It reads plan.json beside this file, runs the commands of the step one after the other, and writes <step>.json there:
for each command the exit code, the time, whether the time limit ended it, and the result files it left. The output of
each command goes into a log of its own, and is printed when the command is done.

It decides nothing. What runs, in which order and what comes next is up to TestMap, which gets the exit code of the
first command that failed. The standard library is enough, so this one file works on Linux and on Windows.
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import signal
import subprocess
import sys
import time
from pathlib import Path

PLAN_VERSION = 2
NOT_FOUND = 127
TIMED_OUT = 124


def main(arguments: list[str], home: Path) -> int:
    if not arguments:
        print("Which step? Usage: run.py <step> [<name of a command> ...]", file=sys.stderr)
        return 2

    plan = json.loads((home / "plan.json").read_text(encoding="utf-8"))
    if plan["version"] != PLAN_VERSION:
        print(f"This plan has version {plan['version']}, and run.py reads version {PLAN_VERSION}.", file=sys.stderr)
        return 2

    step, only = arguments[0], arguments[1:]
    commands = plan["steps"].get(step)
    if commands is None or any(name not in [x["name"] for x in commands] for name in only):
        print(f"The plan has no step {' '.join(arguments)}.", file=sys.stderr)
        return 2

    project = Path(plan["project"])
    records = [run(x, project, home) for x in commands if not only or x["name"] in only]
    exit_code = next((x["exit_code"] for x in records if x["exit_code"] != 0), 0)
    # Written under another name first, so that nobody ever reads half of it.
    draft = home / f"{step}.json.tmp"
    draft.write_text(json.dumps({"step": step, "exit_code": exit_code, "commands": records}, indent=2), encoding="utf-8")
    os.replace(draft, home / f"{step}.json")
    return exit_code


def run(command: dict, project: Path, home: Path) -> dict:
    name, limit = command["name"], command["limit_minutes"]
    folder = project / command["folder"]
    words, inputs = expand(command["command"], project)
    log = home / f"{name}.log"
    before = find(project, command["results"])
    started = time.time()
    clock = time.monotonic()
    timed_out = False

    print(f"===== {name}: {' '.join(words)}", flush=True)
    # The output goes to a file and not through a pipe. A build server that outlives the command would keep a pipe open,
    # and waiting for its end would then never stop.
    with log.open("wb") as output:
        try:
            process = subprocess.Popen(
                words, cwd=folder, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT,
                env=os.environ | command["environment"], start_new_session=os.name != "nt")
            try:
                exit_code = process.wait(limit * 60)
            except subprocess.TimeoutExpired:
                timed_out, exit_code = True, TIMED_OUT
                stop(process)
        except OSError as error:
            exit_code = NOT_FOUND
            output.write(f"{words[0]} can't start: {error}\n".encode())
        if timed_out:
            # TestMap looks for these words.
            output.write(f"\nTime limit reached: {name} was stopped after {limit} minutes.\n".encode())

    seconds = round(time.monotonic() - clock, 1)
    show(log)
    print(f"===== {name}: exit code {exit_code} after {seconds} seconds", flush=True)
    after = find(project, command["results"])
    return {
        "name": name,
        "command": words,
        "inputs": inputs,
        "started": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(started)),
        "seconds": seconds,
        "exit_code": exit_code,
        "timed_out": timed_out,
        "log": log.name,
        # A file from before counts only when this command wrote it again.
        "results": sorted(x for x, state in after.items() if before.get(x) != state),
    }


def expand(command: list, project: Path) -> tuple[list[str], list[str]]:
    """Puts files in the place of an argument like {"files": ["coverage/**/*.xml"], "order_by": ["name='(.*?)'"]}.

    Equal files go in once. What the patterns find in a file decides its place, and its path only when they find the same."""
    words, inputs, seen = [], [], set()
    for argument in command:
        if isinstance(argument, str):
            words.append(argument)
            continue
        files = []
        for path in sorted(find(project, argument["files"])):
            content = (project / path).read_bytes()
            digest = hashlib.sha256(content).hexdigest()
            if digest not in seen:
                seen.add(digest)
                files.append(([digest_of(x, content) for x in argument["order_by"]], path))
        for _, path in sorted(files):
            inputs.append(path)
            words.append(str(project / path))
    return words, inputs


def digest_of(pattern: str, content: bytes) -> str:
    """Stands for everything that the group of the pattern finds, in whatever order. A coverage file has too much of it to keep."""
    return hashlib.sha256(b"\0".join(sorted(x.group(1) for x in re.finditer(pattern.encode(), content)))).hexdigest()


def find(project: Path, patterns: list[str]) -> dict[str, tuple[int, int]]:
    """The files that match, from the top of the project, each with its time and size."""
    found = {}
    for pattern in patterns:
        for path in project.glob(pattern):
            if path.is_file():
                state = path.stat()
                found[path.relative_to(project).as_posix()] = (state.st_mtime_ns, state.st_size)
    return found


def show(log: Path) -> None:
    with log.open("rb") as content:
        while part := content.read(1 << 16):
            sys.stdout.buffer.write(part)
    sys.stdout.buffer.write(b"\n")
    sys.stdout.flush()


def stop(process: subprocess.Popen) -> None:
    """Ends the command and everything that it started."""
    if os.name == "nt":
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True, check=False)
        process.kill()
    else:
        # Again and again, because a process can start another one while the first look goes on.
        while running := started_by(process.pid):
            for pid in running:
                try:
                    os.kill(pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
            time.sleep(0.05)
    process.wait()


def started_by(root: int) -> set[int]:
    """The process, its children and theirs, and what is left in its session after its parent ended."""
    parents, found = {}, set()
    for entry in Path("/proc").iterdir():
        if not entry.name.isdigit():
            continue
        try:
            # The name of the program stands in brackets and can hold anything.
            state, parent, _, session = (entry / "stat").read_text(errors="replace").rpartition(")")[2].split()[:4]
        except (OSError, ValueError):
            continue
        # One that has ended waits only for its parent to look.
        if state in "ZX":
            continue
        parents[int(entry.name)] = int(parent)
        if int(entry.name) == root or int(session) == root:
            found.add(int(entry.name))

    grew = True
    while grew:
        children = {pid for pid, parent in parents.items() if parent in found} - found
        found |= children
        grew = bool(children)
    return found


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:], Path(__file__).resolve().parent))
