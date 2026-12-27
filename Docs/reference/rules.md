# Rules

Which environment a repository's tests run in, which methods an experiment chooses, and what is reported
about a run and a test. A rule here is a decision that can change a result.

This page is written from the code: each rule's text stands beside the function that decides, in a `[Rule]`
attribute. Don't edit the page. Change the text there, then run the unit tests with `TESTMAP_UPDATE_DOCS=1`,
which writes it again.

## Contents

- **Environment:** [test-projects](#test-projects), [operating-system](#operating-system), [sdk](#sdk), [runtime](#runtime), [target-framework](#target-framework), [test-command](#test-command)
- **Choosing methods:** [candidate-method](#candidate-method), [eligible-method](#eligible-method), [method-order](#method-order)
- **Results:** [failed-run](#failed-run), [failure-kind](#failure-kind), [build-check](#build-check), [outcome](#outcome), [impact](#impact), [acceptance](#acceptance)
- [Known failure messages](#known-failure-messages)
- [Versions](#versions)

## Environment

Every question is asked in the same order, and the first source with an answer wins:

1. the project's own **CI** file,
2. the **files of the repository**, such as `global.json` and the project files,
3. a **default**.

**TestMap doesn't read CI files yet**, so today every answer comes from the second or the third. Reading them
is [issue #45](https://github.com/consulthunter/testmap/issues/45).

The answers are saved before the first run, one row for each question, in the table `environment_records`:
the value, the source (`ci`, `global.json`, `project file` or `default`), the file and the line, and the
reason in words. The log has them too, and `project-validation.csv` of `collect-tests` has them in the column
`Environment`.

### test-projects

**Which projects hold tests?**

1. The project file sets `IsTestProject` to true.
2. The project's name ends with `.Tests`.
3. It references a package with `Microsoft.NET.Test.Sdk`, `xunit`, `nunit` or `mstest` in its name.
4. Otherwise it isn't a test project.

- The third step also finds a helper library that references xUnit but holds no test.

Saved in: `csharp_projects.build_metadata`: `IsTestProject` and `TestProjectReason`. Decided by: `ProjectRules.TestProjectReason`.

### operating-system

**Linux or Windows?**

1. **CI**, once it is read.
2. **Project files:** Windows, when a project in the solutions sets `UseWPF` or `UseWindowsForms`, targets the Windows platform, a `-windows` framework or the old .NET Framework (`net48` and similar), has a `win…` runtime identifier, or references a package with `windowsdesktop` or `microsoft.windows` in its name.
3. **Default:** Linux.

- One such project is enough, also when it isn't a test project.
- This decides for the baseline run of the whole repository. The later runs for one method use the Docker context of the config (`DefaultContext`), whatever this rule says.

Saved in: `environment_records`. Decided by: `EnvironmentRules.OperatingSystem`.

### sdk

**Which .NET SDK builds the repository?**

1. **CI**, once it is read.
2. **`global.json`** at the top of the repository, when it names an SDK version. `dotnet` then picks an installed SDK by the `rollForward` in the same file, and fails when none fits.
3. **Default:** the newest SDK in the image.

- TestMap passes no version on. This is how `dotnet` chooses, and the record says what it was given. [SETUP.md](../SETUP.md) lists the SDKs in the images.
- A `global.json` in a deeper folder isn't used, because the build and the tests start at the top. Two later steps start in a project's folder, where the nearest one counts: the build that checks a generated test, and the mutation run for one method.

Saved in: `environment_records`. Decided by: `EnvironmentRules.Sdk`.

### runtime

**Which .NET runtime do the tests run on?**

1. **CI**, once it is read.
2. **Default:** the newest runtime in the image, because the images set `DOTNET_ROLL_FORWARD=latestMajor`.

- So a test built for .NET 8 runs on the newest .NET, although .NET 8 is installed too. .NET applies this setting also when the version a program asks for is there ([Microsoft](https://learn.microsoft.com/en-us/dotnet/core/versions/selection)).
- Tests for the old .NET Framework run on Windows and aren't affected.

Saved in: `environment_records`. Decided by: `EnvironmentRules.Runtime`.

### target-framework

**Which target framework do the tests run as?**

1. **CI**, once it is read.
2. **Project files:** the newest framework that every test project lists. .NET 5 and later come before .NET Core and .NET Standard, and the old .NET Framework comes last.
3. **Default:** when the test projects share no framework, `dotnet test` gets none and runs every framework that a project lists.

- This decides for the baseline run of the whole repository. The later runs for one method, which are its own baseline and every attempt, use the **first** framework that its test project lists. That can be another one.
- A framework set in `Directory.Build.props` isn't seen. A project without one of its own counts as sharing none.

Saved in: `environment_records`. Decided by: `EnvironmentRules.TargetFramework`.

### test-command

**Which command runs the tests?**

1. **CI**, once it is read.
2. **Default:** `dotnet test <solution> --framework <framework>`, once for each solution and without a filter.

- TestMap adds a coverage collector, and the options that write result files. It tries `XPlat Code Coverage` first and then `Code Coverage;Format=Cobertura`, and stops at the first that gives a coverage file. So the tests can run twice.
- A run for one method uses `dotnet test <test project>`. Its first collector follows the project's packages: `XPlat Code Coverage` with `coverlet.collector`, else `Code Coverage;Format=Cobertura`.

Saved in: `environment_records`. Decided by: `EnvironmentRules.TestCommand`.

## Choosing methods

An experiment asks these for every repository, after its own tests have run.

### candidate-method

**Which methods are looked at?**

1. It is a method of the repository as it was cloned: no constructor or property, no generated code, nothing TestMap added.
2. It isn't in a test class, a test project, or a folder or project named `test` or `tests`.
3. The run of the repository's own tests measured its line coverage, and that coverage is between `MinCoverageThreshold` and `MaxCoverageThreshold` (0% to 99% by default).

- Only coverage that was matched to exactly this method counts. A method without a measurement is left out; it doesn't count as 0%.
- With several measurements in the range, the newest one counts.

Saved in: `candidate_inventory`, one row for each method that was looked at. Decided by: `CandidateMethodSelector.LoadCoverageCandidatePoolAsync`.

### eligible-method

**Can an experiment choose this method?**

1. No, when no existing test was found for it.
2. No, when the repository's own tests haven't been run yet.
3. No, when the existing test isn't in the results of that run.
4. No, when the existing test didn't pass there.
5. Otherwise yes.

- The newest saved test run counts, which an experiment makes just before it chooses. A test with several cases, such as a theory, passed only when every case passed.

Saved in: `candidate_inventory.is_experiment_eligible`, with the reason in `ineligibility_reason`. Decided by: `SelectionRules.IneligibilityReason`.

### method-order

**Which of the methods come first?**

1. **Random** (`CandidateCohort.Randomize`, on by default): an order made from the seed and the method's own name, so the same commit always gives the same methods, and a higher limit keeps the ones that were already chosen.
2. **Otherwise** methods whose test calls them directly come first, then those a test reaches through another method, then the rest. Within each, the order of `CandidateSelectionStrategy` holds.

- The first `CandidateLimit` methods are taken.
- A run that reuses a saved list of methods (`CandidateCohort.Mode` is `Reuse`) keeps that list and never uses the random order.

Saved in: `candidate_methods`. Decided by: `MethodSelectionService.OrderCandidatesAsync`.

## Results

These read the log and the measurements of a run.

### failed-run

**Why did a run fail?**

1. The first entry of the table under [Known failure messages](#known-failure-messages) with a message in the log gives the stage and the category.
2. Otherwise the stage is `unknown` and the category `unknown_failure`.

- The log is read only when a run gave no test result, or when a step before the tests failed. A test that ran and failed isn't a failed run.
- The runner writes the name of the collector into every test log. So a test run without a result and without another known message is sorted as `coverage_collection_failure`, not as unknown.

Saved in: `test_runs.failure_analysis`, with the line that matched. Decided by: `OutcomeRules.FailedRun`.

### failure-kind

**What kind of failure did a model's attempt end in?**

1. `Generation`: the reply held no test, or the test couldn't be put into the test file.
2. `Compilation`: the [check before the build](#build-check) or the build itself found errors, or the stage of the [failed run](#failed-run) is `restore` or `build`.
3. `Runtime`: a test didn't pass, or the stage is `test` or `coverage`.
4. `Infrastructure`: the stage is `infrastructure`, the baseline run before the attempt failed, or TestMap itself had an error.
5. `Unknown`: the stage is `unknown`.

- A failed assertion is `Runtime` too. TestMap doesn't tell the two apart.
- An agent's attempt has `tool_attempts.validation_outcome` in its place.

Saved in: `generation_attempts`: `failure_kind`, `failure_stage` and `failure_category`. Decided by: `GeneratedTestExecutionService.MapFailureKind`.

### build-check

**When is a model's test turned down before the build?**

1. The check was skipped, or found no new error in the test file: it is built.
2. A new syntax error: it isn't built, and the failure category is `MalformedGeneratedCode`.
3. Only errors about references, assemblies or the test framework: it is built, because the check often can't see those and the build can.
4. Any other new error: it isn't built, and the category is `CompilerSemantic`.

- Every error with a number from CS1000 to CS1999 counts as syntax. That includes `CS1061`, a member that doesn't exist, and `CS1503`, an argument of the wrong type.
- Agents have no such check. Their tests are always built.
- `EnableRoslynValidation` in the config switches it off.

Saved in: `generation_attempts`: `failure_stage` is `roslyn-pre-build`, with the category. Decided by: `RoslynPreBuildDecisionClassifier.Classify`.

### outcome

**What does an attempt count as?**

1. `ValidationFailed`: the test didn't compile.
2. `ValidatedEvidencePositive`: every test of its project passes, and coverage or the mutation score got better.
3. `FailedEvidencePositive`: one of these got better, but not every test passes.
4. `ValidatedLowImpact`: every test passes, and neither got better.
5. `ValidatedImpactUnknown`: every test passes, and neither could be measured.
6. `ValidationFailed`: everything else, such as a failing test without a gain, or no test that ran.

- The rule [impact](#impact) says what better means.
- All tests of the test project run, not only the new one.
- An agent's attempt gets the same labels from `ToolPostAttemptMeasurementService.Classify`, with one difference in what passing means: there a skipped test is fine, and for a model's test it counts as not passed.

Saved in: `generated_test_executions.test_classification` and `classification_reason`. For an agent `tool_attempts.observed_outcome`. Decided by: `OutcomeRules.Outcome`.

### impact

**When did a test make something better?**

1. **Coverage** of the method went up by at least 0.01, which is one percentage point.
2. **The mutation score** went up by at least 1 percentage point.
3. Either one is enough. A value that wasn't measured before or after doesn't count, and isn't zero.

- The attempt is compared with the baseline of the same method.
- These limits have a version of their own, which the result files call `measurement_policy_version`.

Saved in: `coverage_delta` and `mutation_score_delta` of the attempt. Decided by: `EvaluationImpactPolicy.Evaluate`.

### acceptance

**When does `generate-tests` keep a test?**

1. It compiles (`RequireCompilationSuccess`).
2. Tests ran (`RequireTestsToRun`).
3. Every test passes (`RequireAllTestsPass`).
4. Coverage got better, and by more than `MinCoverageImprovement` (`RequireCoverageImprovement`).

- Each step can be switched off in the config, under `GenerationConfig.Acceptance`. All are on by default.
- An experiment keeps no test. There the [outcome](#outcome) counts.

Saved in: the log. A test that is kept is committed in the working copy. Decided by: `OutcomeRules.RejectionReason`.

## Known failure messages

Read from top to bottom. The first row with a message in the log wins, in any letter case.

| Stage | Category | Messages |
|---|---|---|
| `infrastructure` | `docker_engine_failure` | `Cannot connect to the Docker daemon`, `error during connect`, `The system cannot find the file specified`, `no such host` |
| `restore` | `package_restore_failure` | `NU1101`, `NU1102`, `NU1301`, `NU1302`, `NU1303`, `NU1304`, `Unable to find package`, `Unable to load the service index`, `Response status code does not indicate success: 401`, `Response status code does not indicate success: 403` |
| `build` | `image_dependency_missing` | `mono: command not found`, `mono: not found`, `msbuild: command not found`, `xbuild: command not found`, `nuget: command not found`, `No such file or directory: mono` |
| `build` | `platform_mismatch` | `NETSDK1100`, `NETSDK1136`, `WindowsDesktop`, `UseWPF`, `UseWindowsForms`, `Microsoft.NET.Sdk.WindowsDesktop` |
| `build` | `sdk_or_workload_missing` | `MSB4019`, `NETSDK1147`, `The SDK '`, `Workload installation failed`, `was not found. Install the`, `It was not possible to find any installed .NET SDKs` |
| `build` | `compilation_failure` | `Build FAILED.`, `: error CS`, `: error MSB`, `: error NU`, `CSC : error` |
| `test` | `test_execution_failure` | `Test Run Aborted`, `The active test run was aborted`, `No test is available`, `testhost`, `Could not find testhost` |
| `coverage` | `coverage_collection_failure` | `Could not find data collector`, `XPlat Code Coverage`, `Unable to find a datacollector with friendly name`, `coverage` |

## Versions

Each group has a version, which goes up when one of its rules decides differently. Every run and every experiment is saved with all of them, as `rules_version` in `test_runs`, `experiment_runs` and the manifest beside the results.

| Rules | Version |
|---|---|
| Environment | `environment-1` |
| Choosing methods | `selection-1` |
| Results | `outcome-1` |
| [Assertions and how strong they are](../ASSERTIONS.md) | `strength-1` |
