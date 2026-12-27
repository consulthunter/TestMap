# Target files

The format of every file that `targets` and `check-projects` write. [Targets](../components/targets.md) says how to
make and use them.

All of them are written by TestMap and not meant to be edited. Text is UTF-8 with `\n` line ends, times are UTC,
fingerprints are SHA-256 in lower case, and file names have no folder. A file is written under another name first
and then moved into place, so a half-written one never has the real name.

## The target file

Three kinds share one layout. `schema_version` says where the targets came from:

| `schema_version` | Made by | Points to |
|---|---|---|
| 1 | `targets create --input` | `rejections` |
| 2 | `check-projects` | `derivation` |
| 3 | `targets create --url` | `resolution` |

```yaml
schema_version: 1
generated_at_utc: 2026-07-16T18:15:08.2703159+00:00
source:
  file: targets.csv
  sha256: <of the source file>
rejections:
  file: targets-rejections-<first 12 characters of the fingerprint>.csv
  sha256: <of that file>
targets:
- target_id: 1122595d8c0c0f50460242a569a00627c074244c50f1d8c9667461d155ab1877
  repository: consulthunter/testmap-example
  url: https://github.com/consulthunter/testmap-example.git
  commit: 867ab17d3141bc0e6d696486bd8edb67546c00d1
  source_rows:
  - 1
```

| Field | Holds |
|---|---|
| `source.file` | name of the source file. Kind 3 has none |
| `source.sha256` | fingerprint of the source file. Kind 3: of the address exactly as it was typed |
| `source.kind`, `source.url` | kind 3 only: `github_repository_url`, and the address as typed |
| `target_id` | SHA-256 of `<owner>/<repository>\|<commit>`, all in lower case |
| `repository`, `commit` | in lower case; the commit has 40 characters |
| `url` | `https://github.com/<repository>.git` |
| `source_rows` | the rows it came from, in order, where 1 is the first after the header. Kind 3: `[1]` |
| `derivation` | kind 2 only, see below |

Kind 1 has at least one target and kind 3 has exactly one. Kind 2 may have none, when nothing fell into its group.

**What TestMap checks when it reads one:** the layout above, every `target_id` worked out again, no target twice,
and the fingerprint of the file it points to. For kind 2 it also compares each target with its line in the report,
and for kind 3 with the resolution.

**The fingerprint of the whole target file** is stored with every run and result, as `manifest_sha256`. Copying a
file keeps it. Making the same file again changes it, because of the time in it.

`derivation` in kind 2:

```yaml
derivation:
  kind: project_test_presence
  category: tests_detected          # or no_tests_detected
  policy_name: project-test-presence
  policy_version: 1
  report:
    file: <report>
    sha256: <of the report>
```

## Rows that were left out

`<target file>-rejections-<fingerprint>.csv`, also when nothing was left out:

`report_schema_version`, `source_file`, `source_row`, `raw_name`, `raw_commit`, `rejection_kind`, `summary`

| `rejection_kind` | |
|---|---|
| `MissingName`, `MissingCommit` | the field is empty |
| `InvalidRepositoryName` | not `owner/repository` |
| `InvalidCommit` | not 40 hexadecimal characters, or only zeros |
| `MalformedRecord` | the row can't be read. Reading stops there |

## From an address

`<owner>-<repository>-targets-resolution-<fingerprint>.yaml`, also when it failed:

| Field | Holds |
|---|---|
| `resolution_schema_version` | 1 |
| `requested_at_utc`, `completed_at_utc` | |
| `requested_url`, `requested_url_sha256` | the address as typed |
| `repository`, `canonical_url` | what it was read as |
| `provider` | `github.com` |
| `policy_name`, `policy_version` | `github-default-branch-head`, `1` |
| `authentication_mode` | `authenticated` or `anonymous`, never the token |
| `status` | see below |
| `resolved_repository`, `default_branch`, `resolved_commit` | only when `Resolved` |
| `resolution_passes` | 1, or 2 when it had to start over |
| `reason_kind`, `retry_after_utc` | only when it failed; the time only for `RateLimited`, and only if GitHub gives one |
| `summary` | one sentence |

`status`: `Resolved`, `RepositoryUnavailable`, `RepositoryIdentityMismatch`, `AuthenticationFailed`,
`AuthorizationFailed`, `RateLimited`, `EmptyRepository`, `DefaultBranchUnavailable`, `CommitUnavailable`,
`CommitMismatch`, `InconsistentResolution`, `ServiceUnavailable`, `ResolutionFailed`.

## `targets verify`

`<target file>-status.csv`:

`report_schema_version`, `manifest_sha256`, `target_id`, `repository`, `requested_commit`, `resolved_commit`,
`status`, `verified_at_utc`, `summary`

`status`: `Available`, `RepositoryUnavailable`, `AuthenticationFailed`, `RateLimited`, `CommitUnavailable`,
`VerificationFailed`. (`InvalidTarget` is a known name that this version doesn't write.)

## `check-projects`

`<target file>-project-check.yaml` is written last, so when it is there, the other three are complete. Those three
have their fingerprint in the name and are never written over with something else.

```yaml
bundle_schema_version: 1
generated_at_utc: ...
input: {file: ..., sha256: ..., schema_version: 1}
policy: {name: project-test-presence, version: 1}
complete: true                      # always
classification_complete: false      # true when every target was settled
artifacts:
  report: {file: ..., sha256: ..., records: ...}
  tests_detected: {file: ..., sha256: ..., records: ...}
  no_tests_detected: {file: ..., sha256: ..., records: ...}
```

The report has the same `input` and `policy`, a `summary` with `input_targets`, `tests_detected`,
`no_tests_detected`, `indeterminate` and `by_status`, and under `observations` one entry for each target, in the
order of the target file:

| Field | Holds |
|---|---|
| `target_id`, `repository`, `requested_commit` | the target |
| `observed_commit` | the commit GitHub gave |
| `status` | see below |
| `evidence_category`, `evidence_path` | only for `TestsDetected`: `TestDirectory`, `TestProjectFile` or `TestSourceFile`, and the path in the repository |
| `tree_complete` | whether GitHub sent the whole list of files. Empty when it sent none |
| `reason_kind` | only when it isn't settled |
| `policy_name`, `policy_version`, `summary`, `checked_at_utc` | |

`status`: `TestsDetected`, `NoTestsDetected`, and, not settled: `InvalidTarget`, `RepositoryIdentityMismatch`,
`RepositoryUnavailable`, `AuthenticationFailed`, `AuthorizationFailed`, `RateLimited`, `CommitUnavailable`,
`CommitMismatch`, `TreeUnavailable`, `TreeTruncated`, `ServiceUnavailable`, `CheckFailed`.

Exit codes: 0 when all are settled, 2 when some aren't, 1 when nothing was written.

## A run

`target-execution-<first 12 characters of the target file's fingerprint>.csv` in the output folder. It is there
with every target as `Pending` before the first one starts, and a new run of the same target file starts it over:

`report_schema_version`, `manifest_sha256`, `target_id`, `repository`, `requested_commit`, `resolved_commit`,
`status`, `failure_stage`, `failure_kind`, `summary`, `started_at_utc`, `completed_at_utc`

| `status` | |
|---|---|
| `Pending`, `Materialized` | waiting; the code is there and the work goes on |
| `Completed` | the target's work is done. Single attempts can still have failed |
| `WorkspaceBusy`, `AuthenticationFailed`, `RepositoryUnavailable`, `CommitUnavailable`, `MaterializationFailed` | the code couldn't be put in place; `failure_kind` says more |
| `PipelineFailed` | a step stopped with an error, or a check of the working copy failed |
| `InvalidTarget`, `RateLimited`, `IntegrityFailed` | known names that this version doesn't write |
