# Targets

A target is one repository at one exact commit. A target file is the list of them that a study runs on. It is
made once, checked, and then only read, so every model and every tool works on the same code.

- [The fields of each file](../reference/target-files.md)
- [All settings](../CONFIG.md)

## Make a target file

**From a list.** A comma- or tab-separated file with the columns `name` and `lastCommitSHA`. Other columns are
ignored.

```csv
name,lastCommitSHA
consulthunter/testmap-example,867ab17d3141bc0e6d696486bd8edb67546c00d1
```

```powershell
dotnet run --project TestMap -- targets create --input targets.csv --output targets.yaml
```

- `name` is `owner/repository`, or its `https://github.com/` address. The commit must have all 40 characters: a
  branch, a tag or a short commit isn't exact enough.
- A row that can't be used goes to a second file with the reason, and the rest goes on. The command fails only
  when no row is left.
- The same repository and commit twice become one target that lists both rows. Two commits of one repository are
  two targets.
- `--delimiter comma` or `tab` settles it when the header holds both.

**From one address.** The commit is then the newest one on the repository's default branch.

```powershell
dotnet run --project TestMap -- targets create --url https://github.com/consulthunter/TestMap-Example
```

- Without `--output`, the file is `<owner>-<repository>-targets.yaml` in the present folder.
- Only `https://github.com/<owner>/<repository>` works. An address of a branch, a folder or a pull request is
  refused.
- You can't choose a branch or a commit here. Use a list for that.
- **A repository that was renamed or moved is refused,** not followed. Give its present address.
- TestMap asks for the repository's name and default branch before and after it reads the commit. If they changed
  in between, it starts over once, and then gives up.
- An address that can't be read leaves a file that says why, and no target file. An older target file stays as it
  was.
- When GitHub's limit is reached, the command ends instead of waiting. That file says when to try again, if GitHub
  gives a time.

`GITHUB_TOKEN` is used when it is set. The files say only whether there was one.

## Check it

**Are the commits still there?**

```powershell
dotnet run --project TestMap -- targets verify --file targets.yaml
```

This copies each repository with its whole history to a temporary folder, looks for the commit, deletes the copy,
and writes one row for each target to `targets-status.csv`. The command also ends with exit code 0 when targets are missing, so read the
summary it prints.

**Do the repositories have tests?**

```powershell
dotnet run --project TestMap -- check-projects --file targets.yaml
```

This asks GitHub for the list of files at each commit and downloads none of them. It is a first look, at
names only. A repository **has tests** when one path fits:

| | Fits | Doesn't fit |
|---|---|---|
| **a folder** called `test` or `tests` | `tests/Parser.cs`, `src/Test/a.txt` | `unittests/a.cs` |
| **a project** with `test` or `tests` as a word of its own | `My.Tests.csproj`, `test-tools.fsproj` | `MyTests.csproj`, `Testing.csproj` |
| **a source file** that ends in `Test` or `Tests` | `ParserTests.cs`, `parser_test.cs` | `Latest.cs`, `TestHelper.cs` |

Capital letters matter only at the end of a source file's name, so that `Latest.cs` isn't one. The first path in
alphabetical order is noted as the evidence.

So a yes means that something looks like tests. Whether they build, run and pass shows when the repository is
collected.

| It says | When |
|---|---|
| `TestsDetected` | a path fits. This also counts when GitHub cut the list short |
| `NoTestsDetected` | the list was complete and nothing fits |
| anything else | not settled: no access, a limit, a missing commit, or a list that was cut short with nothing found |

**A repository that isn't settled is never counted as one without tests.** The command then ends with exit code 2
and still writes its files.

It writes four files beside the target file: `targets-project-check.yaml`, which points to the other three, the
full report, and two new target files, with tests and without. Give the file with `tests-detected` in its name to
the next command.

## Use it

Set `RuntimeConfig.FilePaths.TargetFilePath` to the target file. `experiment` takes nothing else. `collect-tests`
and `generate-tests` still accept a plain list of addresses, which have no fixed commit, so don't measure with
that.

**Keep the files together.** A target file names the report it came from and the report's fingerprint. If that
report is missing or was changed, TestMap refuses the target file. Don't edit any of them by hand: make a new one.

Each target has its own folder, database and artifacts, so two commits of one repository never share anything. A study's
database is a copy of [what was collected](../SETUP.md#saved-databases) at that commit:

```text
<TempDirPath>/<owner>/<repository>/<commit>/               the working copy
<OutputDirPath>/<owner>/<repository>/<commit>/analysis.db
<OutputDirPath>/<owner>/<repository>/<commit>/artifacts/
<OutputDirPath>/target-execution-<start of the file's fingerprint>.csv
```

The last one lists every target and how it ended. It is there from the start, so a target that couldn't be
fetched is still in it.

**When you report a study, count from the target file.** Targets that were gone, or failed, belong in the total
with their reason.

## Before and after each attempt

TestMap checks that the working copy is the right repository, at the right commit, with no changes. It does so
before it reads the code, before the baseline, when an experiment starts, before and after each attempt, after the
attempt is undone, and before results are written. After an attempt, changes are expected and only the commit and
the repository have to fit.

A check that fails stops the work, or makes the attempt a failure. Undoing an attempt always goes back to the
target's commit, never to wherever an agent left the repository. The database keeps the
status of each experiment and attempt, and the log says what a failed check found.

## When something goes wrong

| You see | Why | What to do |
|---|---|---|
| `Target delimiter is ambiguous` | the header has commas and tabs | add `--delimiter` |
| `Target manifest provenance report is missing or has changed` | the report isn't beside the target file, or was edited | copy the files together, or make them again |
| `RepositoryIdentityMismatch` | the repository was renamed or moved | use its present name |
| `RepositoryUnavailable` | it is gone or private, or the name is wrong | check it in a browser. GitHub gives the same answer for all of these |
| `CommitUnavailable` | the commit was removed from the repository | choose another commit, as a new target |
| `WorkspaceBusy` | another TestMap is using this target's folder | wait for it, or use other folders |
| `MaterializationFailed` | among others: the folder has changes that TestMap didn't make, or belongs to another repository | the project's log says which. TestMap never deletes such changes |
| `RateLimited` | GitHub's limit | set `GITHUB_TOKEN`, and try again later |
