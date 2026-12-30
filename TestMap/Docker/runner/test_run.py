"""python3 -m unittest discover -s TestMap/Docker/runner"""

from __future__ import annotations

import contextlib
import io
import itertools
import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path

import run


class RunTests(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.home = Path(folder.name) / "home"
        self.project = Path(folder.name) / "project"
        self.home.mkdir()
        self.project.mkdir()

    def command(self, name: str, code: str, **other) -> dict:
        return {
            "name": name, "command": [sys.executable, "-c", code], "folder": ".", "limit_minutes": 1, "results": [],
            "environment": {}, **other
        }

    def run_step(self, steps: dict, *arguments: str, version: int = run.PLAN_VERSION) -> tuple[int, dict | None, str]:
        plan = {"version": version, "project": str(self.project), "steps": steps}
        (self.home / "plan.json").write_text(json.dumps(plan), encoding="utf-8")
        output = io.TextIOWrapper(io.BytesIO(), encoding="utf-8")
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(io.StringIO()):
            code = run.main(list(arguments), self.home)
        output.flush()
        record = self.home / f"{arguments[0]}.json" if arguments else None
        return code, json.loads(record.read_text()) if record and record.exists() else None, output.buffer.getvalue().decode()

    def test_every_command_runs_and_the_first_failure_is_the_exit_code(self) -> None:
        code, record, output = self.run_step({"build": [
            self.command("build-1", "print('one')"),
            self.command("build-2", "import sys; print('two', file=sys.stderr); sys.exit(3)"),
            self.command("build-3", "import sys; print('three'); sys.exit(4)"),
        ]}, "build")

        self.assertEqual(3, code)
        self.assertEqual(3, record["exit_code"])
        self.assertEqual([0, 3, 4], [x["exit_code"] for x in record["commands"]])
        self.assertEqual("two", (self.home / "build-2.log").read_text().strip())
        self.assertLess(output.index("one"), output.index("two"))
        self.assertIn("three", output)
        self.assertRegex(record["commands"][0]["started"], r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$")

    def test_only_the_named_commands_run(self) -> None:
        steps = {"tests-other": [self.command("a", "print(1)"), self.command("b", "print(2)")]}
        _, record, _ = self.run_step(steps, "tests-other", "b")
        self.assertEqual(["b"], [x["name"] for x in record["commands"]])
        self.assertEqual(2, self.run_step(steps, "tests-other", "c")[0])

    def test_results_are_the_files_that_the_command_wrote(self) -> None:
        folder = self.project / "coverage"
        folder.mkdir()
        (folder / "old.trx").write_text("old")
        (folder / "again.trx").write_text("old")
        code = ("import pathlib; p = pathlib.Path('coverage'); (p / 'x').mkdir(); (p / 'again.trx').write_text('longer');"
                "(p / 'x' / 'new.xml').write_text(''); (p / 'other.txt').write_text('')")
        _, record, _ = self.run_step(
            {"tests": [self.command("tests-1", code, results=["coverage/*.trx", "coverage/**/*.xml"])]}, "tests")
        self.assertEqual(["coverage/again.trx", "coverage/x/new.xml"], record["commands"][0]["results"])

    def test_files_take_the_place_of_their_argument_and_equal_ones_count_once(self) -> None:
        for name, content in (("a/1.xml", "same"), ("b/2.xml", "same"), ("c/3.xml", "other")):
            (self.project / name).parent.mkdir()
            (self.project / name).write_text(content)
        command = self.command("merge", "import sys; print(len(sys.argv) - 1)")
        command["command"] += [{"files": ["*/*.xml"], "order_by": []}, "last"]
        _, record, output = self.run_step({"merge": [command]}, "merge")
        self.assertEqual(["a/1.xml", "c/3.xml"], record["commands"][0]["inputs"])
        self.assertEqual("last", record["commands"][0]["command"][-1])
        self.assertIn("\n3\n", output.replace("\r", ""))

    def test_the_order_of_files_comes_from_what_is_in_them(self) -> None:
        """Their folders have a random name, and each file has its own time in it."""
        def files(first: str, second: str, third: str, time: int) -> list[str]:
            project = self.project / str(time)
            for folder, name, line in ((first, "A.Tests", 1), (second, "B.Tests", 1), (third, "B.Tests", 0)):
                (project / folder).mkdir(parents=True)
                (project / folder / "c.xml").write_text(
                    f'<coverage timestamp="{time}"><package rate="{time}" name="{name}"><line hits="{line}" />')
            argument = {"files": ["*/c.xml"], "order_by": ['<package [^>]*?name="([^"]*)"', 'hits="(0)"']}
            _, inputs = run.expand([argument], project)
            named = {f"{first}/c.xml": "first", f"{second}/c.xml": "second", f"{third}/c.xml": "third"}
            return [named[x] for x in inputs]

        orders = [files(*folders, time) for time, folders in enumerate(itertools.permutations("abc"))]
        self.assertEqual([orders[0]] * 6, orders)

    def test_a_command_gets_its_variables_beside_those_of_the_container(self) -> None:
        code = "import os; print(os.environ['OF_THE_PLAN'], 'PATH' in os.environ)"
        _, _, output = self.run_step(
            {"tests": [self.command("tests-1", code, environment={"OF_THE_PLAN": "yes"})]}, "tests")
        self.assertIn("yes True", output)

    def test_a_command_starts_in_its_folder(self) -> None:
        (self.project / "src").mkdir()
        _, _, output = self.run_step(
            {"mutation": [self.command("mutation-1", "import os; print(os.getcwd())", folder="src")]}, "mutation")
        self.assertIn(str((self.project / "src").resolve()), output)

    def test_a_program_that_is_missing_is_a_failure_of_that_command(self) -> None:
        missing = self.command("merge-1", "")
        missing["command"] = ["no-such-program"]
        code, record, output = self.run_step({"merge": [missing, self.command("merge-2", "print('next')")]}, "merge")
        self.assertEqual(run.NOT_FOUND, code)
        self.assertEqual([run.NOT_FOUND, 0], [x["exit_code"] for x in record["commands"]])
        self.assertIn("no-such-program can't start", output)

    def test_the_time_limit_ends_the_command_and_everything_it_started(self) -> None:
        # The child starts a grandchild and ends, so that nothing but the session leads to that one.
        beat = "import pathlib, time\nwhile True: pathlib.Path('beat').write_text(str(time.time())); time.sleep(0.02)"
        child = f"import subprocess, sys; subprocess.Popen([sys.executable, '-c', {beat!r}])"
        code = f"import subprocess, sys, time; subprocess.run([sys.executable, '-c', {child!r}]); time.sleep(60)"
        started = time.monotonic()
        exit_code, record, output = self.run_step(
            {"tests": [self.command("tests-1", code, limit_minutes=1.5 / 60)]}, "tests")
        self.assertLess(time.monotonic() - started, 20)
        self.assertEqual(run.TIMED_OUT, exit_code)
        self.assertTrue(record["commands"][0]["timed_out"])
        self.assertIn("Time limit reached: tests-1", output)
        last = (self.project / "beat").read_text()
        time.sleep(0.3)
        self.assertEqual(last, (self.project / "beat").read_text())

    def test_something_left_running_does_not_hold_the_step_up(self) -> None:
        code = "import subprocess, sys; subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(15)'])"
        started = time.monotonic()
        self.assertEqual(0, self.run_step({"build": [self.command("build-1", code)]}, "build")[0])
        self.assertLess(time.monotonic() - started, 10)

    def test_output_that_is_no_text_is_passed_on(self) -> None:
        code = "import sys; sys.stdout.buffer.write(bytes([0xc3, 0xa9]))"
        self.assertIn("é", self.run_step({"build": [self.command("build-1", code)]}, "build")[2])

    def test_a_step_or_a_version_that_it_does_not_know_runs_nothing(self) -> None:
        steps = {"build": [self.command("build-1", "print(1)")]}
        self.assertEqual((2, None), self.run_step(steps, "other")[:2])
        self.assertEqual((2, None), self.run_step(steps, "build", version=run.PLAN_VERSION + 1)[:2])
        self.assertEqual(2, self.run_step(steps)[0])

    def test_it_reads_the_plan_that_testmap_writes(self) -> None:
        """The same file is the expected output of a unit test in C#."""
        fixture = Path(__file__).resolve().parents[3] / "TestMap.UnitTests" / "Fixtures" / "Plan" / "plan.json"
        plan = json.loads(fixture.read_text(encoding="utf-8"))
        self.assertEqual(run.PLAN_VERSION, plan["version"])
        for commands in plan["steps"].values():
            for command in commands:
                self.assertEqual({"name", "command", "folder", "limit_minutes", "results", "environment"}, set(command))
                run.expand(command["command"], self.project)
                run.find(self.project, command["results"])


if __name__ == "__main__":
    unittest.main()
