"""File I/O helpers for reading evaluation results and artifact folders."""

from __future__ import annotations

import glob as _glob
from pathlib import Path

import pandas as pd

from analysis import tables
from analysis.schema import RESULTS_SCHEMA_VERSION


def glob_paths(patterns: list[str] | tuple[str, ...]) -> list[Path]:
    """Expand one or more glob patterns and return sorted unique paths."""
    paths: list[Path] = []
    for pattern in patterns:
        matches = _glob.glob(pattern, recursive=True)
        paths.extend(Path(m) for m in matches)
    seen: set[Path] = set()
    result: list[Path] = []
    for p in paths:
        if p not in seen:
            seen.add(p)
            result.append(p)
    return sorted(result)


def read_results_csvs(patterns: list[str] | tuple[str, ...]) -> pd.DataFrame:
    """Read and concatenate all experiment result CSV files matching *patterns*.

    Returns an empty DataFrame if no files are found.
    """
    paths = glob_paths(patterns)
    if not paths:
        return pd.DataFrame()
    frames: list[pd.DataFrame] = []
    for p in paths:
        try:
            df = pd.read_csv(p, low_memory=False)
            df["_source_file"] = str(p)
            frames.append(df)
        except Exception as exc:
            print(f"[warn] Could not read {p}: {exc}")
    if not frames:
        return pd.DataFrame()
    return pd.concat(frames, ignore_index=True)


def read_result_grains(
    patterns: list[str] | tuple[str, ...],
) -> tuple[pd.DataFrame, pd.DataFrame, pd.DataFrame]:
    """Read result CSVs and partition them into attempts, generated tests and test results.

    When an attempt file is selected directly, its generated-test and test-result
    siblings are discovered automatically. Result files must declare
    ``results_schema_version``, ``row_kind``, and a non-empty ``attempt_id``.

    Only the current results schema is read. A file of TestMap version 3 (schema 3.0 or
    4.0) is refused, because it lacks the count and strength of assertions.

    A folder that ``testmap export tables`` wrote stands for the result files in it.
    """
    paths: list[Path] = []
    exported: dict[Path, Path] = {}
    for path in glob_paths(patterns):
        if not tables.is_export(path):
            paths.append(path)
            continue
        for file in tables.result_files(path):
            paths.append(file)
            exported[file] = path
    if not paths:
        return pd.DataFrame(), pd.DataFrame(), pd.DataFrame()

    result_paths = {
        path for path in paths
        if path.suffix.lower() == ".csv"
    }
    discovered = set(result_paths)
    for path in list(result_paths):
        if path.name.endswith(("-generated-tests.csv", "-test-results.csv")):
            continue
        stem = path.stem
        for suffix in ("generated-tests", "test-results"):
            sibling = path.with_name(f"{stem}-{suffix}{path.suffix}")
            if sibling.exists():
                discovered.add(sibling)

    frames: list[pd.DataFrame] = []
    for path in sorted(discovered):
        df = pd.read_csv(path, low_memory=False)
        required = {"results_schema_version", "row_kind", "attempt_id"}
        missing = required - set(df.columns)
        if missing:
            raise ValueError(f"{path} is not a current result CSV; missing {sorted(missing)}.")
        versions = {str(version).strip() for version in df["results_schema_version"]}
        if versions - {RESULTS_SCHEMA_VERSION}:
            raise ValueError(_wrong_schema_message(path, versions))
        if df["attempt_id"].isna().any() or df["attempt_id"].astype(str).str.strip().eq("").any():
            raise ValueError(f"{path} contains rows without canonical attempt_id values.")
        df["_source_file"] = str(path)
        if path in exported and "tool_artifact_path" in df.columns:
            df["tool_artifact_path"] = df["tool_artifact_path"].map(
                lambda x: str(exported[path] / x), na_action="ignore")
        frames.append(df)

    combined = pd.concat(frames, ignore_index=True) if frames else pd.DataFrame(
        columns=["results_schema_version", "row_kind", "attempt_id"])
    known = {"attempt", "generated_test", "test_result"}
    unknown = set(combined["row_kind"].dropna().astype(str)) - known
    if unknown:
        raise ValueError(f"Unknown result row_kind values: {sorted(unknown)}.")

    def grain(kind: str) -> pd.DataFrame:
        return combined[combined["row_kind"] == kind].copy().reset_index(drop=True)

    return grain("attempt"), grain("generated_test"), grain("test_result")


def _wrong_schema_message(path: Path, versions: set[str]) -> str:
    message = (
        f"{path} has results_schema_version {', '.join(sorted(versions))}, and this version of "
        f"TestMap reads only {RESULTS_SCHEMA_VERSION}."
    )
    if versions & {"3.0", "4.0"}:
        message += (
            " TestMap version 3 wrote it, so analyze it with the Analysis folder of that version: "
            "the tag eval-jan10 for the evaluation of January 2027, or the newest v3 tag."
        )
    return message


def find_databases(patterns: list[str] | tuple[str, ...]) -> list[Path]:
    """Return all SQLite database paths matching *patterns*.

    A folder that ``testmap export tables`` wrote stands for a database of each repository in it.
    """
    paths: list[Path] = []
    for path in glob_paths(patterns):
        paths.extend(tables.databases(path) if tables.is_export(path) else [path])
    return paths


def find_artifact_dir(
    artifacts_root: str | Path | None,
    experiment_id: str | int,
    candidate_id: str | int,
    tool_id: str,
) -> Path | None:
    """Return the artifact directory for a specific tool attempt, or None if absent."""
    if artifacts_root is None:
        return None
    p = Path(artifacts_root) / str(experiment_id) / "attempts" / str(candidate_id) / tool_id
    return p if p.is_dir() else None


def read_log_excerpt(
    log_path: str | Path | None,
    max_lines: int = 50,
) -> str:
    """Return the last *max_lines* lines of a log file as a single string."""
    if log_path is None:
        return ""
    p = Path(log_path)
    if not p.exists():
        return ""
    try:
        lines = p.read_text(encoding="utf-8", errors="replace").splitlines()
        return "\n".join(lines[-max_lines:])
    except Exception:
        return ""


def read_text_artifact(
    artifact_dir: Path | None,
    filename: str,
    max_chars: int = 4000,
) -> str:
    """Read a named file from an artifact directory, truncated to *max_chars*."""
    if artifact_dir is None:
        return ""
    p = artifact_dir / filename
    if not p.exists():
        return ""
    try:
        text = p.read_text(encoding="utf-8", errors="replace")
        return text[:max_chars]
    except Exception:
        return ""


def ensure_output_dir(output_dir: str | Path) -> Path:
    """Create *output_dir* (including parents) if it does not exist and return it."""
    p = Path(output_dir)
    p.mkdir(parents=True, exist_ok=True)
    return p
