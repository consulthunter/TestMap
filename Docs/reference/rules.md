# Rules

Which methods and projects count as tests, which environment they run in, which methods an experiment
chooses, and what is reported about a run and a test. A rule here is a decision that can change a result.

This page is written from the code: each rule's text stands beside the function that decides, in a `[Rule]`
attribute. Don't edit the page. Change the text there, then run the unit tests with `TESTMAP_UPDATE_DOCS=1`,
which writes it again.

## Contents

- **Finding tests:** [test](#test), [test-projects](#test-projects), [found-tests](#found-tests), [result-method](#result-method), [redundant-test](#redundant-test)
- **Environment:** [ci-job](#ci-job), [ci-test-projects](#ci-test-projects), [operating-system](#operating-system), [sdk](#sdk), [runtime](#runtime), [target-framework](#target-framework), [test-command](#test-command), [what-to-test](#what-to-test), [coverage-tool](#coverage-tool), [what-to-mutate](#what-to-mutate), [image](#image), [image-dotnet](#image-dotnet), [attempt-container](#attempt-container), [project-framework](#project-framework), [what-to-mutate-for-a-method](#what-to-mutate-for-a-method), [time-limit](#time-limit), [collection](#collection), [machine](#machine)
- **Choosing methods:** [candidate-method](#candidate-method), [gap](#gap), [eligible-method](#eligible-method), [method-order](#method-order), [example-test](#example-test), [untested-method](#untested-method), [first-test](#first-test), [smell-candidate](#smell-candidate), [test-group](#test-group)
- **Results:** [failed-run](#failed-run), [failure-kind](#failure-kind), [build-check](#build-check), [passed](#passed), [outcome](#outcome), [impact](#impact), [acceptance](#acceptance), [image-check](#image-check), [flaky-test](#flaky-test), [repair](#repair), [smell-outcome](#smell-outcome), [group-outcome](#group-outcome)
- **[Tasks](#tasks):** [add-tests](#add-tests), [remove-smell](#remove-smell), [reduce-tests](#reduce-tests)
- [Known failure messages](#known-failure-messages)
- [Versions](#versions)

## Finding tests

TestMap asks the project itself: the compiler for what an attribute is, and MSBuild for the project as it is
after all its imported files. No setting names a framework or an attribute.

### test

**Which methods are tests, and of which framework?**

1. **By class.** The compiler finds the class of an attribute. It is a test when that class, or one it derives from, is `Xunit.FactAttribute` (xUnit), `TestMethodAttribute` (MSTest) or `TUnit.Core.BaseTestAttribute` (TUnit), or when it implements `ITestBuilder` or `ISimpleTestBuilder` (NUnit) or `Xunit.v3.IFactAttribute` (xUnit). These are the classes that the frameworks themselves look for.
2. **By name**, only when the compiler can't find that class, or one it derives from, because the project's packages didn't load: `Fact` and `Theory` are xUnit, `Test`, `TestCase`, `TestCaseSource` and `Theory` are NUnit, `TestMethod` and `DataTestMethod` are MSTest, and `Test` is TUnit.
3. Of several frameworks with that name, the namespace written before it decides, then the frameworks that the project uses. When they leave more than one, it is a test whose framework is empty.
4. Otherwise it isn't a test.

- Each method is decided by itself. A class gets the framework that most of its tests have.
- A project's own attribute counts when it derives from one of these. So do packages that build on a framework, such as FsCheck, Avalonia and SkippableFact.
- Not found: tests without an attribute (Fixie, Machine.Specifications), in F# or Visual Basic, and in code that is only written during the build.

Saved in: `members`: `is_test_member`, `test_framework`, `test_detection` (`type` or `name`) and `test_detection_reason`. Decided by: `TestRules.Detect`.

### test-projects

**Which projects hold tests?**

1. MSBuild sets `IsTestProject` to false for it, and it isn't an application that runs its own tests: no.
2. It has a test, by the rule [test](#test), in a class that isn't abstract: yes.
3. MSBuild sets `IsTestProject` to true and it uses SpecFlow or Reqnroll, which write the tests during the build: yes.
4. Otherwise no. So a helper library that uses a test framework and holds no test isn't a test project.

- MSBuild's answers are those of the finished project, after `Directory.Build.props` and all other imported files. For several target frameworks, it is asked about the newest. When MSBuild can't read a project, only the project file counts, and `ProjectSourceReason` says so.
- MSBuild alone isn't enough: the package `xunit.core` calls every library that uses it a test project.
- No method of a project that uses a test framework is chosen for an experiment, whether it is a test project or not.

Saved in: `csharp_projects.build_metadata`: `IsTestProject`, `TestProjectReason`, `TestFrameworks` and `ProjectSource`. Decided by: `ProjectRules.TestProject`.

### found-tests

**Are the tests that were found the ones that ran?**

1. **The run** is the one of the repository's own tests, in its own image the first of the check. A skipped test gives a result too, so it counts as one that ran.
2. **The same test:** the class and the method have the same name. A test that a class gets from its base class is the one of the base class.
3. **`ran-not-found`:** a test gave a result, and TestMap didn't find it.
4. **`found-not-run`:** TestMap found a test, and it gave no result.

- This only lists. No test is added to the ones that were found, and none is taken away.
- Methods with the same name in one class count as one, because the results don't name the parameters.
- Results with a name of their own, such as NUnit's `TestName`, don't say which method they belong to. A name that could be one of a method is listed as `ran-not-found`. When a class has results that match no method, the reason of its tests without a result says so.
- TestMap reads the code of a project for [one of its target frameworks](#project-framework). When the tests run for every framework, a test that only another one has, such as after `#if NETFRAMEWORK`, isn't found, and the reason says that this can be why.
- Without any result there is nothing to compare, and the reason says that.

Saved in: `test_detection_differences`, one row for each such test with its reason, and the counts in `environment_records` under `found-tests`. Decided by: `FoundTestRules.Compare`.

### result-method

**Which test method does a result belong to?**

1. The one with the class and the method that the result file names. The arguments of a case are taken off first: NUnit writes `Add(1)` as the name of the method, and `Sums("x")` or `Typed<Int32>` as that of the class.
2. Otherwise the only test method in the repository with that name, such as one in a base class.
3. Otherwise none, and `method_id` is empty.

- Every case of a test with arguments belongs to its method, so a method can have many results in one run.
- A case with a name of its own, such as NUnit's `TestName`, has no method, because the file doesn't say whose it is.
- The result of an attempt goes to the attempt's version of the test, when it changed that one.
- A method can only be chosen when the test that covers it has a result ([eligible-method](#eligible-method)).

Saved in: `test_results.method_id`. Decided by: `TestMemberIndex.Resolve`.

### redundant-test

**Which tests add nothing to the others?**

1. Not judged: the test is [flaky](#flaky-test), or didn't pass in the baseline.
2. **Needed:** it is the only one that kills a mutant, or the only one that runs it.
3. Not judged: it runs no mutant that was tested.
4. Not judged: it runs a mutant whose list of tests isn't whole. Stryker doesn't say which test found a mutant that made the tests run too long, and a test that isn't found in the code can't be named.
5. **Possibly redundant:** every mutant that it kills is also killed by another test, and every mutant that it runs is also run by another one.
6. **The set that can go together:** the possibly redundant tests are looked at in a fixed order, and each one goes when the rule still holds without those that went before it. First those that kill the fewest mutants, then those that run the fewest, then the last one by name.

- Being redundant belongs to a set. Each of two equal tests is redundant by itself, and only one of them can go.
- A test that is flaky or didn't pass takes the place of no other.
- Of a mutant in code that runs once for all tests (static), only the tests that killed it count. Stryker can't tell who ran it, and one that made the tests run too long doesn't count.
- A mutant counts once for each report that it is in, so that no report of the repository loses one.
- It says nothing about code without mutants, and nothing about what a test tells its reader. A line that only this test covers and that has no mutant isn't noticed.
- About two in a hundred killing tests are missing from Stryker's lists by accident. So a test that is needed for a single mutant may not be.
- Without a saved image of the repository nobody knows which tests are flaky, and the command says so.
- The same is asked about a generated test: needed means that it does something that no test of the repository did, and possibly redundant that it repeats them. An attempt has only the mutants of its target method, or of its file.

Saved in: the file that [`redundant-tests`](../components/measurements.md#redundant-tests) writes. Decided by: `RedundantTestRule.Judge`.

## Environment

Every question is asked in the same order, and the first source with an answer wins:

1. the project's own **CI** file,
2. the **files of the repository**, such as `global.json` and the project files,
3. a **default**.

[ci-job](#ci-job) chooses one job from the workflow files, and the other questions ask that job. What the job
doesn't say, or can't be read for certain, comes from the second or the third source, with the reason.

The answers are saved before the first run, one row for each question, in the table `environment_records`:
the value, the source (`ci`, `global.json`, `project file` or `default`), the file and the line, and the
reason in words. The log has them too, and `project-validation.csv` of `collect-tests` has them in the column
`Environment`.

### ci-job

**Which job of the project's CI is followed?**

1. Only a job of a GitHub Actions workflow that runs `dotnet test` can be followed. It has to run at least **one** test project that TestMap found, with a command that TestMap can read.
2. A command doesn't count when its filter picks tests, such as `Category=Fast`. A filter that only leaves tests out, such as `Category!=Slow`, is fine.
3. Of several such jobs, the one that runs the **most** of those test projects. This comes before the system: a job on Windows that runs more of them wins over one on Linux.
4. Among those that run equally many: one on Linux, then one that runs for a push or a pull request, then one without an open condition, then one without a filter, then the one whose SDK can be read.
5. Of the combinations of a matrix, the one with the newest framework and then the newest SDK. What is still equal goes by the order of the files.
6. **Default:** `none`. The reason then says where the search ended.

- A job that leaves test projects out is followed too. [ci-test-projects](#ci-test-projects) counts them.
- TestMap follows the repository's own reusable workflows and composite actions. It doesn't read scripts, other CI systems or workflows of other repositories, and names those it meets in the reason.
- Values from the matrix, `env`, inputs, `defaults` and `working-directory` are filled in. A value that comes from anywhere else, such as a secret, an earlier step or a loop, is never guessed.
- The workflow files are only read. Nothing in them is run.
- Whether a filter leaves out only a few tests isn't counted. A filter that only takes away is trusted to do so.

Saved in: `environment_records`, with the line of the `dotnet test`. Decided by: `CiRules.Job`.

### ci-test-projects

**How many of the test projects does that job run?**

1. **CI:** a count such as `1 of 3`: the test projects that the job runs with a command that TestMap can read, of all that TestMap found. The reason names the others.
2. **Default:** `0 of 3`, when no job is followed.

- The baseline still runs **every** test project in the solutions. So those that the job leaves out get that job's settings too.
- When some are left out, the log has a warning.

Saved in: `environment_records`. Decided by: `CiRules.TestProjects`.

### operating-system

**Linux or Windows?**

1. **CI:** Linux, when the job runs on Linux. Windows, when it runs on Windows and a project needs it, as in the next step.
2. **Project files:** Windows, when a project in the solutions sets `UseWPF` or `UseWindowsForms`, targets the Windows platform, a `-windows` framework or the old .NET Framework (`net48` and similar), has a `win…` runtime identifier, or references a package with `windowsdesktop` or `microsoft.windows` in its name.
3. **Default:** Linux.

- One such project is enough, also when it isn't a test project.
- A framework that a project lists only on Windows doesn't count, as long as it lists others.
- When the CI tests only on Windows or macOS and no project needs Windows, TestMap takes Linux and the reason names the job. It doesn't try Windows afterwards.
- In a repository's own image, the later runs for one method follow this answer too. In the shared image it decides only for the baseline run of the whole repository, and the later runs use the Docker context of the config (`DefaultContext`), whatever this rule says.

Saved in: `environment_records`. Decided by: `EnvironmentRules.OperatingSystem`.

### sdk

**Which .NET SDK builds the repository?**

1. **CI:** the version that `actions/setup-dotnet` installs before the tests. Of several, the newest, unless the `global.json` at the top names a version: that then picks among them.
2. **`global.json`** at the top of the repository, when it names an SDK version. `dotnet` then picks an installed SDK by the `rollForward` in the same file, and fails when none fits.
3. **Default:** the newest SDK in the image.

- A repository's own image is built from this answer. The rule `image-dotnet` says how.
- **The shared image doesn't use it.** There, `dotnet` picks by the `global.json` or takes the newest, whatever the CI installs. [SETUP.md](../SETUP.md) lists its SDKs.
- A GitHub runner also has SDKs of its own, and `dotnet` takes the newest of all when no `global.json` picks. So a job can have built with a newer SDK than the one it installs.
- A `global.json` in a deeper folder isn't used, because the build and the tests start at the top. The mutation run for one method starts in a project's folder, where the nearest one counts. In the shared image, so does the build that checks a generated test.

Saved in: `environment_records`. Decided by: `EnvironmentRules.Sdk`.

### runtime

**Which .NET runtime do the tests run on?**

1. **A repository's own image:** the one of their framework. When that isn't in the image, the next newer that is. The image sets `DOTNET_ROLL_FORWARD=Major`.
2. **The shared image:** the newest in the image, because it sets `DOTNET_ROLL_FORWARD=latestMajor`.

- So in the shared image a test built for .NET 8 runs on the newest .NET, although .NET 8 is installed too. .NET applies this setting also when the version a program asks for is there ([Microsoft](https://learn.microsoft.com/en-us/dotnet/core/versions/selection)).
- Tests for the old .NET Framework run on Windows and aren't affected.
- A CI runs them on the runtime of their framework, as a repository's own image does.

Saved in: `environment_records`. Decided by: `EnvironmentRules.Runtime`.

### target-framework

**Which target framework do the tests run as?**

1. **CI:** the framework that the job gives to `dotnet test`, when every test project lists it. Of several, the newest that they all list.
2. **Project files:** the newest framework that every test project lists. .NET 5 and later come before .NET Core and .NET Standard, and the old .NET Framework comes last.
3. **Default:** when the test projects share no framework, `dotnet test` gets none and runs every framework that a project lists.

- Which ones a project lists is what MSBuild says about the finished project, after `Directory.Build.props` and all other imported files, for Linux: a project can list more for Windows alone. Only a project that has none on Linux gets those for Windows. When MSBuild can't read a project, its file alone counts.
- A condition with `IsOSPlatform` asks the machine that TestMap runs on, not the container. So on a Windows machine such a project can still have frameworks that are only for Windows.
- This decides for everything that is measured in the whole repository: its tests, their coverage and mutation testing. [project-framework](#project-framework) says what follows for each project.

Saved in: `environment_records`. Decided by: `EnvironmentRules.TargetFramework`.

### test-command

**Which command runs the tests?**

1. **CI:** `dotnet test <solution or project> --framework <framework>` with the `--configuration` and the `--filter` of the job, once for each solution or project in [what-to-test](#what-to-test). The build before it gets the configuration too.
2. **Default:** the same without a configuration or a filter.

- Only those values are taken from the CI. Each is checked and passed on by itself, never as the text of the command. Test projects that the job leaves out run with its settings too.
- Mutation testing and the runs for one method use neither the configuration nor the filter. So their coverage is that of a Debug build, also when the CI tests Release.
- TestMap adds a coverage collector, chosen by [coverage-tool](#coverage-tool), and the options that write result files.
- A run for one method uses `dotnet test <test project>`.
- `dotnet test` can run nothing and still end well. So a solution or project that leaves no result file in any try makes the run a failure (`tests_not_run`), and what the others gave is kept. One project of a solution that ran nothing isn't noticed here; [found-tests](#found-tests) then counts its tests as having no result.

Saved in: `environment_records`. Decided by: `EnvironmentRules.TestCommand`.

### what-to-test

**What is built and tested?**

1. **One solution that holds every test project:** that solution. Of several, the one that the CI job tests, then the one with the most projects, then the one nearest to the top of the repository.
2. **CI:** when no solution holds them all, the solutions and projects that the job tests, in its order.
3. **What the CI leaves out, or without a job:** the solutions with the most test projects first, and then each test project that is left by itself.

- Every test project runs **once**. A solution that would run one of them a second time isn't taken, and its other test projects run by themselves.
- A repository's own image is built from the same list. So a solution without tests, such as one with samples, isn't built, and can't make the repository fail.
- Which projects are test projects is the rule [test-projects](#test-projects).
- TestMap finds projects through solutions. A test project that is in none isn't known, and doesn't run.

Saved in: `environment_records`. Decided by: `PlanRules.TestTargets`.

### coverage-tool

**Which tool collects the coverage?**

1. **CI:** Microsoft's, when the job runs the test project with `--collect "Code Coverage"` or under `dotnet-coverage`.
2. **Packages:** `XPlat Code Coverage`, which is coverlet, when the test project has `coverlet.collector`. MSBuild says so, so the package can also come from a `Directory.Build.props` or another file that the project imports.
3. **Default:** `Code Coverage;Format=Cobertura`, which is Microsoft's. `Microsoft.NET.Test.Sdk` brings it along.

- A CI that asks for `XPlat Code Coverage` changes nothing by itself: without the package, that tool finds nothing.
- Test projects with different tools run separately, also when one solution holds them. Otherwise only some of them would get coverage.
- **Every test project has a coverage file of its own**, also when one command tests a whole solution. By itself, the SDK puts the files of Microsoft's tool into one, in the order in which the projects end. The number of branches depends on that order, so TestMap merges the files itself, always in the same one.
- **The other tool** gets a turn only for a command that left no coverage file and wasn't ended by the time limit. Its tests then run a second time, and both results are stored.
- The runs for one method use the tool of their test project, so their coverage compares with the baseline's.
- `coverlet.msbuild`, which a CI switches on with `/p:CollectCoverage=true`, isn't used.

Saved in: `environment_records`; `coverage_reports.successful_collector`, and each try in `collection_metadata`. Decided by: `PlanRules.CoverageTools`.

### what-to-mutate

**What is mutated in a baseline?**

1. **One solution** that holds every test project and every source project that they reference: Stryker goes through that solution once. It is chosen in the same way as in [what-to-test](#what-to-test).
2. **Otherwise** each of those source projects once, together with all the test projects that reference it, also through another project.
3. **Nothing**, when the test projects reference no source project and no solution holds them.

- Stryker runs all tests that reach a mutant, also after one has failed (`--disable-bail`), so not only the first test that kills it is known. That holds for baselines and attempts.
- Stryker builds the projects itself, as Debug, whatever the CI tests. It gets the framework that the tests run as ([target-framework](#target-framework)). Without one it picks a framework by itself, and so it does for a project that doesn't list this one.
- **The score of the repository** counts the mutants of all runs together: detected ones by all that count. It isn't the average of the runs, since a project with three mutants would then weigh as much as one with three hundred.
- Each run of Stryker leaves a report of its own in `mutation_testing_reports`.

Saved in: `environment_records`. Decided by: `PlanRules.MutationTargets`.

### image

**Which image do the tests run in?**

1. **On Linux:** an image of the repository's own, for this commit. It holds the .NET versions below, the packages, the source and the compiled output. Its containers have no folder of the host, and no network while tests run.
2. **On Windows:** the shared image with every SDK, and the checkout as a folder that the container can write to. `generate-tests` uses it too for a repository without a test project.

- When its own image can't be built or doesn't pass its check, the repository fails with the phase and the reason. TestMap never takes the shared image instead.
- The image is saved and used again. Its name ends in a fingerprint of the recipe, so another .NET image or another recipe gives another name. When only an image with another fingerprint is there, the repository fails with `image_changed`, unless the setting `RebuildChanged` allows a new one.
- The coverage tools and Stryker aren't in it. Each has a layer of its own on top, which TestMap builds again when the shared image has another version. [collection](#collection) says what that means for earlier results.
- Tools that nobody knows are never taken for the same ones. When the shared image has no label with its tools, the repository fails with `image_tools` until `setup` has built it again.
- What a step runs is in no image either: the plan and the script go into each container when it starts.
- An experiment uses this image for the baseline of each method and for measuring every attempt. An agent itself works in the image of its tool, as before, and only what it changed is measured here.
- An experiment doesn't start on a repository that got no image, because its attempts would then be measured in another environment than its baseline.

Saved in: `environment_records`, and `image/<run>/image-check.json` in the output folder. Decided by: `ImageRules.Image`.

### image-dotnet

**Which .NET versions are in a repository's own image?**

1. **`global.json`** at the top of the repository, when it names an exact SDK.
2. **CI:** the SDK that the `sdk` rule took from the job. An exact version is taken as it is. For one like `8.0.x` it is the SDK of that .NET version in the shared image.
3. **`global.json`** again, when it names less than an exact SDK, such as `9.0.0`: the SDK of that .NET version in the shared image.
4. **Default:** the newest SDK in the shared image, also when the version asked for isn't in it.
5. **Also:** the SDK of the newest .NET that a project in the solutions targets, when that is newer. And for each older .NET that a test project targets, its runtime without the SDK.

- A GitHub runner has newer SDKs of its own beside the one a job installs. That is why a job can build a newer framework than its SDK knows, and why the image then gets a second SDK.
- The shared image has .NET 6 to 10. Tests for an older one run on the next newer that is in the image.
- The runtime of the newest .NET is always there, because the image starts from Microsoft's.

Saved in: `environment_records`. Decided by: `ImageRules.DotNet`.

### attempt-container

**What does an attempt's container start from?**

1. **The repository's own image:** every build, test run and mutation run gets a new container of it, with the source and the compiled output of the commit. Only the files that the attempt changed, added or deleted are changed in it.
2. **No network**, unless a project file changed: a `.csproj`, `.props`, `.targets`, `.sln` or `.slnx` file, `packages.lock.json`, `packages.config`, `nuget.config` or `global.json`. Then the container has one only while `dotnet restore` runs, before the build and the tests.
3. **In the shared image**, the container works in the checkout itself and has a network.

- What counts as changed is what git says, compared with the commit. Files that git ignores stay out, and the log names ignored source files. So do build output, the folders of the agent tools, and links.
- The baseline of a method runs in the same way without any changed file, so a test that needs a network fails on both sides.
- Without the network for new packages, an agent that adds one would always fail to build. The models change only test files, so their attempts never have a network.
- A changed file gets a time after the build in the image, by Docker's clock. Otherwise the compiler could skip it.
- The build that checks a generated test starts at the top of the repository, like the build of the image. In the shared image it starts in the project's folder.

Saved in: the log of the attempt. Decided by: `ImageRules.NeedsPackages`.

### project-framework

**For which target framework is a project's code read?**

1. The one that the tests run as, by [target-framework](#target-framework), when the project lists it.
2. Otherwise the one that MSBuild builds for tests of that framework: the newest of the same family that isn't newer, then .NET Core, then .NET Standard.
3. Otherwise the newest that the project lists. That is so when the test projects share no framework.

- Code after a condition such as `#if NET8_0_OR_GREATER` is there for some frameworks only. So everything that has to do with a project uses this one: its methods, tests, metrics and smells, and the links between them.
- **The runs for one method**, which are its own baseline and every attempt, test and mutate with this framework of the test project. So they build the code that the method was chosen from.
- A library that another one uses in another framework, such as one for .NET Standard, is read in that one as well, but only to follow calls through it.

Saved in: `csharp_projects.default_build_target`, and all that the project lists in `build_targets`. Decided by: `EnvironmentRules.ProjectFramework`.

### what-to-mutate-for-a-method

**What is mutated for one method?**

1. The project that holds the method, with the one test project that the generated test is in.
2. When that project's file isn't there, or is the test project itself, the run fails and says so. No other project takes its place.

- The baseline of the method and every attempt mutate the same project, so their scores compare.

Saved in: `mutation_testing_reports.source_project_path`. Decided by: `PlanRules.MutationSource`.

### time-limit

**When is a command in a container ended?**

1. A build, or merging the coverage: after `BuildMinutes`, 60 by default.
2. A test run: after `TestMinutes`, 60 by default.
3. A run of Stryker: after `MutationMinutes`, 720 by default.

- Everything that the command started ends with it. The next command of the step still runs.
- Stryker writes its report last. So a run that is ended has no score at all, and the log says that the time was up.
- Each command has a limit of its own, so a repository whose tests run in two commands can take twice as long.
- The limits are the settings under [`Docker.Limits`](../CONFIG.md#runtimeconfig). They aren't part of what an experiment was measured with: a limit takes a result away, and never changes one.

Saved in: `steps/<run>/` in the output folder: the time and the exit code of every command. Decided by: `PlanRules.MinutesFor`.

### collection

**Is what was collected from a repository used again?**

1. **`collect-tests`:** never. It always collects again, into a new database.
2. **`experiment`, no:** when the repository has no saved image, or runs in the shared one.
3. **`experiment`, no:** when something is another one now: the commit; the image by its id, which stands for the packages and .NET; the versions of Stryker and the coverage tools; an answer about the environment, such as the framework, what is tested or what is mutated; the steps that run; [how much of the machine](#machine) a container gets; the settings `StrykerConcurrency`, `ProjectAssertions` for this repository, or `MaxTestCodeDepth`; the versions of the rules or of the code analysis; the packages that read the code; or the layout of the database.
4. **`experiment`, no:** when the baseline failed, or lacks test results, usable coverage or one of the reports that mutation testing should leave.
5. **Yes** otherwise. No code is analyzed again, no test runs and no mutant.
6. **In an output folder that holds an experiment,** its own database is used, and the run stops when something of the above is another one now. A new version of the packages that read the code is only a warning there.

- The log says what is different or missing.
- It can come from `collect-tests` or from any experiment on the same commit, also one with another output folder: [saved databases](../SETUP.md#saved-databases).
- Some tests may fail in it. That is a result, not a reason to run them again.
- The sessions of Stryker and the processors count because a busier machine can make a mutant time out. The time limits don't count: a limit takes a result away, and what lacks a result isn't kept.
- An update of TestMap that changes none of this collects nothing again.
- When Stryker gives no report for a repository, every start tries again.
- When a project couldn't be analyzed, or its packages couldn't be downloaded for the analysis, the next start analyzes the code again. Until that works, the database isn't kept for other experiments.
- An experiment that goes on skips the attempts that are done. It stops when they were measured with another image, other tools, another `StrykerConcurrency`, another share of the machine or other rules, because one experiment can't mix the two.

Saved in: `environment_records`: the run that the results come from, in `collection-key` what it was collected with, and in `collection-analysis` whether all code was analyzed. `candidate_baselines.stable_key`: what an experiment was measured with. Decided by: `CollectionRules.Reuse`.

### machine

**What runs at the same time, and with how much of the machine?**

1. **Kept back** for TestMap and Docker: one processor of up to four, otherwise two, and an eighth of the memory (`KeepProcessors`, `KeepMemoryGb`).
2. **Agents** get a third of the other processors for themselves, two for each agent (`AgentProcessors`, `ProcessorsPerAgent`). Further agents wait before their attempt starts.
3. **Mutation testing** gets all the rest, and runs alone: one run at a time over all repositories, with no build and no test beside it. Its limits are the same for a baseline and every attempt, and also when no agent runs.
4. **Builds, tests, coverage and the building of images** share that rest with each other, four processors for each (`ProcessorsPerBuild`). None starts while mutation testing runs or waits.
5. **Everything else** goes on meanwhile: clones, model calls, and reading the code.

- Stryker works out how long a mutant may take from a run of the unchanged tests. On a machine that gets busier after that, a mutant that would have survived runs out of time, and that counts as detected.
- The memory is divided like the processors. Docker can't limit the building of an image, so that only takes its place.
- Time spent waiting counts for no time limit, and for no duration in the results.
- With `AgentProcessors` 0, an agent counts as a build. Mutation testing then waits for the longest attempt.
- Docker's whole size is counted in full gigabytes, so that a small difference after a restart changes nothing.
- Two runs of TestMap on one machine don't know of each other. Don't measure with two at once.

Saved in: `container-runs.csv` in the output folder: for each container its limits, how long it waited, and what ran beside it. The limits are part of what a study is [measured with](#collection). Decided by: `MachineRules.Divide`.

## Choosing methods

An experiment asks these for every repository, after its own tests have run.

### candidate-method

**Which methods are looked at?**

1. It is a method of the repository as it was cloned: no constructor or property, no generated code, nothing TestMap added.
2. It isn't in a test class, a project that holds tests or uses a test framework, or a folder or project named `test` or `tests`.
3. The run of the repository's own tests measured its line coverage or its mutants.

- The rule [gap](#gap) says which of them can be chosen.
- Only coverage that was matched to exactly this method counts. A method without a measurement doesn't count as 0%: its coverage isn't known.

Saved in: `candidate_inventory`, one row for each method that was looked at. Decided by: `CandidateMethodSelector.LoadProductionMethodsAsync`.

### gap

**What do the tests of a method leave open?**

1. A **coverage gap**, when its measured line coverage is between `MinCoverageThreshold` and `MaxCoverageThreshold` (0% to 99% by default). With several measurements in the range, the newest one counts.
2. A **mutation gap**, when a test reached one of its mutants and every test still passed, so that the mutant survived. Its line coverage doesn't matter for this one.
3. Without a gap that `CandidateGaps.Kinds` asks for (`both` by default, `coverage` or `mutation`), the method can't be chosen.
4. With a coverage gap that was asked for, it counts in the group `Coverage`, also when it has both gaps. Otherwise it counts in the group `Mutation`. An [untested method](#untested-method) counts in neither, and has a group of its own.

- A mutant that no test reached is no mutation gap. Its line isn't covered, so it shows in the coverage.
- What wasn't measured is no gap, and the reason says that it wasn't. The mutants of a method weren't measured when none of them was killed, survived, timed out or was left unreached.
- The newest baseline that has mutants of the method counts, with every report of that run. A mutant that one of its reports killed didn't survive.

Saved in: `candidate_inventory`: `has_coverage_gap`, `has_mutation_gap` (both empty when it wasn't measured), `gap_group` and `gap_reason`. The result files have the first three as `coverage_gap`, `mutation_gap` and `gap_group`. Decided by: `SelectionRules.Gaps`.

### eligible-method

**Can an experiment choose this method?**

1. For an [untested method](#untested-method): yes, when the config asks for such methods (`CandidateGaps.UntestedMethods`), the repository's own tests have been run, and there is [a place for its first test](#first-test).
2. No, without a [gap](#gap) that the config asks for.
3. No, when no existing test was found for it.
4. No, when the repository's own tests haven't been run yet.
5. No, when the existing test isn't in the results of that run.
6. No, when the existing test didn't pass there.
7. Otherwise yes.

- The newest run of the repository's own tests counts, never one that measured an attempt. A test with several cases, such as a theory, passed only when every case passed.

Saved in: `candidate_inventory.is_experiment_eligible`, with the reason in `ineligibility_reason`. Decided by: `SelectionRules.IneligibilityReason`.

### method-order

**Which of the methods come first?**

1. **Random** (`CandidateCohort.Randomize`, on by default): an order made from the seed and the method's own name, so the same commit always gives the same methods, and a higher limit keeps the ones that were already chosen.
2. **Otherwise** by the kind of link to their [example](#example-test): `Direct`, `Helper`, `Indirect`, `Possible`, then methods without one. Within each, the order of `CandidateSelectionStrategy` holds.

- The first `CandidateLimit` methods are taken. With `CandidateGaps.CoverageMethods`, `MutationMethods` and `UntestedMethods`, the first ones of each [group](#gap) are taken instead, as many as these say. A group that is too small isn't filled up with methods of another one, and the log says how many are missing.
- A run that uses a saved list of methods (`CandidateCohort.Mode` is `Reuse`) takes the methods of that list, in its order. If one of them can't be chosen, the run stops and says why.
- Only what the repository's own tests showed counts for the order, never what an attempt measured or wrote.

Saved in: `candidate_methods`. Decided by: `MethodSelectionService.OrderCandidatesAsync`.

### example-test

**Which test of a method is its example?**

1. The kind of link decides first: a test that calls the method itself (`Direct`), then one that calls it through code of the tests, such as a helper method or a fixture (`Helper`), then one that calls a method of production code that calls it in turn (`Indirect`), then one that may call it (`Possible`).
2. Among equal kinds the one with the fewest calls in between.
3. Then the one that ran the largest part of the method's mutants in the baseline's mutation testing. A test that Stryker's report says nothing about comes before one that ran none of them.
4. Then the first by the compiler's id of the test.

- Only tests of the repository count, never one that an attempt wrote.
- A link is only possible when the call goes through an interface or a virtual method, and the code doesn't say which of several classes it reaches.
- `MaxIndirectInvocationDepth` limits how many methods of production code can be in between.
- A method without such a test has no example. An experiment takes it only when it is [untested](#untested-method) and the config asks for that.

Saved in: `candidate_inventory.context_evidence_kind`, `candidate_inventory.trace_json`. Decided by: `MethodSelectionService.FindBestTestContextAsync`.

### untested-method

**Which methods count as untested?**

1. Not one that a test is linked to: it has an [example](#example-test).
2. Not one that a test ran: its line coverage is above 0%, or a test reached one of its mutants. It has a test, and only the link to it wasn't found.
3. Otherwise it is untested, and counts in the group `Untested`. Its line coverage was measured as 0%, or it wasn't measured and none of its mutants was reached.

- `CandidateGaps.UntestedMethods` says how many to take. Without it an experiment takes none, and the reason says so. `CandidateGaps.Kinds` and the coverage thresholds don't limit this group.
- A first test gains more easily than one that adds to others, so results of this group belong in a row of their own, and not in one average with the others.
- A method that wasn't measured at all isn't looked at: [candidate-method](#candidate-method).
- Whether a test can call the method isn't checked. A private one can only be tested through a method that calls it.

Saved in: `candidate_inventory.gap_group`, and `ineligibility_reason` for a method that tests run without a link. Decided by: `SelectionRules.IsUntested`.

### first-test

**Where does the first test of a method go?**

1. Only a test project that refers to the method's project can hold it, also when it does so through other projects, and only one with a test that passed in the run of the repository's own tests. Without one there is no place.
2. **The project:** first one that already tests other methods of the same type, then the one with the fewest projects in between, then one whose name begins with the name of the method's project, then the first by path.
3. **The file:** the class there that has the most tests for the type, when there is one. Otherwise a new file, in the folder that matches the one of the method's file, named after that file: `Order.cs` gives `OrderTests.cs`. A number is added when the repository already has a file or a class of that name.
4. **The example for the style** is a test of that class or else of that project, the first by the compiler's id. The prompt says that it isn't a test of the method.

- Models and agents get the same place. An agent can choose another one, and its tests count all the same.
- For a model, a new file starts with the `using` lines of the example's file and an empty class. An agent makes it itself. Either way it is gone after the attempt.
- `generate-tests` uses this rule too, for every method without an [example](#example-test).

Saved in: `candidate_inventory.ineligibility_reason`, when there is no place. Decided by: `FirstTestPlaces.Find`.

### smell-candidate

**Which tests can have a smell removed?**

1. **It has a smell** that `ExperimentConfig.CandidateSmells` names, and the baseline found it. The setting has no default.
2. **It is linked to a method** of production code ([links](../components/measurements.md#links-from-tests-to-methods)). Of several, the one counts that is called directly, over the fewest steps, and of whose mutants the test runs most. The attempt is measured with the project of that method.
3. **It passed** in the run of the baseline, with every case.
4. **It isn't [flaky](#flaky-test)** as far as the check runs of the image show.

- A smell that a whole class has (`lack-of-cohesion`) can't be chosen, because one test can't remove it.
- Which smells are worth removing is for a study to decide. Count them in the repositories first ([how](../CONFIG.md#removing-a-test-smell)), and look at some by hand.
- A repository that runs in the shared image has no check runs, so nobody knows whether its tests are flaky.

Saved in: `candidate_inventory`. Decided by: `TestChangeRules.IneligibilityReason`.

### test-group

**Which tests are a group that can become smaller?**

1. **It starts from the set that can go together** ([redundant tests](#redundant-test)) in the newest baseline.
2. **With each such test** come the tests of its class that take its place.
3. **Two that share a test** are one group, and so on, until no two groups share one.
4. **It is linked to a method** of production code. The one counts that most of its tests are linked to, and then the same as for a [smell](#smell-candidate). The attempt is measured with the project of that method.

- A test of another class that takes a place isn't in the group. It has to stay as it is, so it goes on taking it.
- A group can have one test alone, when all that take its place are in other classes. Then removing it is the only way.
- Flaky tests, and those that didn't pass in the baseline, are in no group.
- The name of a group is its class and its tests. A saved list finds it again by that, so another commit, in which the group has other tests, doesn't have it.

Saved in: `candidate_inventory`, and its tests in `candidate_tests`. Decided by: `TestGroupRules.Group`.

## Results

These read the log and the measurements of a run.

### failed-run

**Why did a run fail?**

1. The first entry of the table under [Known failure messages](#known-failure-messages) with a message in the log gives the stage and the category.
2. Otherwise the stage is `unknown` and the category `unknown_failure`.

- The log is read only when a run gave no test result, or when a step before the tests failed. A test that ran and failed isn't a failed run.
- The command of every test run is in the log, with the name of the collector. So a test run without a result and without another known message is sorted as `coverage_collection_failure`, not as unknown.

Saved in: `test_runs.failure_analysis`, with the line that matched. Decided by: `OutcomeRules.FailedRun`.

### failure-kind

**What kind of failure did an attempt end in?**

1. `Generation`: the reply of a model held no test, or the test couldn't be put into the test file.
2. `Compilation`: the [check before the build](#build-check) or the build itself found errors, or the stage of the [failed run](#failed-run) is `restore` or `build`.
3. `Runtime`: a test didn't pass, no test ran, or the stage is `test` or `coverage`.
4. `Infrastructure`: the stage is `infrastructure`, the baseline run before the attempt failed, or TestMap itself had an error.
5. `Unknown`: the stage is `unknown`.

- One function measures the patch of a model and of an agent, so both get the same kinds.
- A failed assertion is `Runtime` too. TestMap doesn't tell the two apart.
- An agent that ran out of time, broke or changed nothing isn't measured. It has no failure kind in `attempts`, and `status` says how it ended.

Saved in: `attempts`: `failure_kind`, `failure_stage` and `failure_category`. Decided by: `PatchMeasurementService.FailureKindOf`.

### build-check

**When is a model's test turned down before the build?**

1. The check was skipped, or found no new error in the test file: it is built.
2. A new syntax error: it isn't built, and the failure category is `MalformedGeneratedCode`.
3. Only errors about references, assemblies or the test framework: it is built, because the check often can't see those and the build can.
4. Any other new error: it isn't built, and the category is `CompilerSemantic`.

- Every error with a number from CS1000 to CS1999 counts as syntax. That includes `CS1061`, a member that doesn't exist, and `CS1503`, an argument of the wrong type.
- Agents have no such check. Their tests are always built.
- `EnableRoslynValidation` in the config switches it off.

Saved in: `attempts`: `failure_stage` is `roslyn-pre-build`, with the category. Decided by: `RoslynPreBuildDecisionClassifier.Classify`.

### passed

**When did every test of an attempt pass?**

1. Not when the run failed or no test ran.
2. Not when a test failed. Every result is a failure that is neither `Passed` nor one of a test that didn't run.
3. Not when a test was skipped that the baseline didn't skip. That can be a new test that never runs, or an old one that the attempt switched off.
4. Otherwise it passed.

- One function decides it for models and agents.
- **A test that the baseline skips too changes nothing.** Of a test with several cases, one skipped case in the baseline is enough, because the arguments in its name can change from run to run.
- A test that failed in the baseline already still counts against an attempt, the same way for models and agents.

Saved in: `attempts.passed` and `attempts.outcome`. The results themselves are in `test_results`. Decided by: `OutcomeRules.Passed`.

### outcome

**What does an attempt to add tests count as?**

1. `ValidationFailed`: the test didn't compile.
2. `ValidatedEvidencePositive`: every test of its project passes, and coverage or the mutation score got better.
3. `FailedEvidencePositive`: one of these got better, but not every test passes.
4. `ValidatedLowImpact`: every test passes, and neither got better.
5. `ValidatedImpactUnknown`: every test passes, and neither could be measured.
6. `ValidationFailed`: everything else, such as a failing test without a gain, or no test that ran.

- The rule [impact](#impact) says what better means.
- All tests of the test project run, not only the new one.
- The rule [passed](#passed) says when every test passes. Both judge models and agents the same way.
- This is the rule of the task `add-tests`. Another [task](#tasks) has its own, with the same labels: there "evidence positive" means that the attempt did what that task asks for.

Saved in: `attempts.outcome`. Decided by: `AttemptRules.Outcome`.

### impact

**When did a test make something better?**

1. **Coverage** of the method went up by at least 0.01, which is one percentage point.
2. **The mutation score** went up by at least 1 percentage point.
3. Either one is enough. A value that wasn't measured before or after doesn't count, and isn't zero.

- The attempt is compared with the baseline of the same method.
- These limits have a version of their own, which the result files call `measurement_policy_version`.

Saved in: `attempts`: the scores before and after, whose difference is the change. Decided by: `EvaluationImpactPolicy.Evaluate`.

### acceptance

**When does `generate-tests` keep a test?**

1. It compiles (`RequireCompilationSuccess`).
2. Tests ran (`RequireTestsToRun`).
3. Every test [passes](#passed) (`RequireAllTestsPass`).
4. Coverage got better by more than `MinCoverageImprovement`, or the mutation score got better. With `RequireCoverageImprovement` true only coverage counts, and with false this isn't asked.

- Each step can be switched off in the config, under `GenerationConfig.Acceptance`. All are on by default.
- An experiment keeps no test. There the [outcome](#outcome) counts.

Saved in: the log. A test that is kept is committed to a branch of its own in the working copy. Decided by: `AttemptRules.RejectionReason`.

### image-check

**Is a repository's own image kept?**

1. The tests run three times, each time in a new container without a network.
2. **Not kept**, when a run finds no tests.
3. **Kept**, when all three find the same tests: the same assembly, class and name with the arguments.
4. **Kept with a warning**, when the names differ but all three find the same test methods: the same assembly, class and method, without the arguments.
5. **Not kept** otherwise. The repository then fails with the category `image_check`.
6. **A saved image** has passed already. The tests run once in it, for the baseline, and have to find the same test methods as when it was saved.

- The names of some tests change from run to run, for example with a random argument. That alone doesn't cost a repository. The warning and `image-check.json` name the methods and how many cases each run found, so one that finds far fewer in one run can be seen.
- The method comes from the result file. xUnit and MSTest write it there as it is. NUnit adds the arguments, which TestMap takes off again, or writes a custom name in its place. When no method can be read, the whole name is compared, and `image-check.json` counts those tests.
- A failing test doesn't matter here, because only names are compared. The results of each run are kept, and the next rule reads them.
- The first of the three runs is also the baseline, so its coverage and results are the ones stored.

Saved in: `image/<run>/image-check.json` in the output folder; `images.yaml` beside the targets; a failure in `test_runs.failure_analysis`. Decided by: `ImageRules.Check`.

### flaky-test

**Which of a repository's own tests are flaky?**

1. **Flaky**, when a test passes in one of the three check runs of the image and fails in another.
2. **By its name**, when every run has that name. So each case of a test with arguments counts for itself.
3. **By its method**, when the names of some cases change from run to run, such as with a random argument. Only those cases are judged, and together: all of them pass in one run, and one fails in another.

- There is no score. A test that is skipped in one run isn't flaky for that, and one that fails every time is failing, not flaky.
- Three runs miss a test that fails rarely, so a paper should say "flaky in three runs".
- The list belongs to its three runs, not to the image. Checking the same image again can give another list.
- The runs have no network. A test that needs one fails each time, and isn't flaky here.
- The tasks `remove-smell` and `reduce-tests` leave out a flaky test, and [redundant tests](#redundant-test) aren't judged by it. Nothing else is decided by it: the test still counts in the baseline as the first run found it.

Saved in: `flakyTests` in `image/<run>/image-check.json`; `flaky` in `images.yaml` beside the targets. Decided by: `ImageRules.Flaky`.

### repair

**What does a repair see, and when is nothing left to repair?**

1. **A repair sees** its last test, and what the build and the tests said about it. An agent sees the same when it runs them.
2. **The chain ends** with the first attempt whose tests all [pass](#passed), also without a gain. Otherwise it ends after the fifth attempt.
3. **With `ShowScoresInRepairs` true,** the chain goes on after a pass without a [gain](#impact). The next prompt says so, and has coverage and the mutation score before and after.

- Left out, the setting is false for `experiment`. Coverage and the mutation score are what a study compares, and an agent isn't shown them either.
- Left out, it is true for `generate-tests`, which compares nothing and keeps only what made something better.
- The gaps that were found before the first attempt are in every prompt, whatever the setting says.
- Every attempt is measured in full either way.

Saved in: `showScoresInRepairs` in `experiment_matrix_work_items.effective_profile_json`. Decided by: `RepairRules.IsFinished`.

### smell-outcome

**When is a test smell removed?**

1. `ValidationFailed`: the code didn't compile, or no test ran.
2. `FailedEvidencePositive`: not every test [passes](#passed), and the smell is gone.
3. `ValidationFailed`: not every test passes, and the smell is still there.
4. `ValidatedLowImpact`: every test passes, and at least one of the conditions below doesn't hold.
5. `ValidatedImpactUnknown`: every test passes, no condition is broken, and at least one couldn't be looked at.
6. `ValidatedEvidencePositive`: every test passes, and all conditions hold.
7. **`smell-gone`:** neither the test nor a new test has one of the chosen smells that the test had.
8. **`no-new-smell`:** no changed test has a kind of smell that it didn't have, no new test has one that the changed test didn't have.
9. **`tests-kept`:** the test is still there under its name, and so is every other test of the project.
10. **`assertions-kept`:** the test and the new ones together still have an assertion, if it had one.
11. **`only-test-class`:** no code or project file but that of the test changed.
12. **`lines-kept`:** every line of production code that the tests ran before is still run.
13. **`mutants-kept`:** every mutant that was killed before, or that made the tests run too long, still is.

- Each condition is saved by itself, with a number before and after where it has one, so a study can also count them in another way. `assertions-kept` allows fewer assertions: what they checked is what the mutants show, and the numbers say how many went.
- XNoseNext decides whether the smell is there. The [table of smells](../components/measurements.md#test-smells) says what it looks at, and the prompts say the same. A smell that moves into a helper method isn't seen there any more.
- `lack-of-cohesion` of a whole class isn't looked at, because any change of a test can tip it.
- Lines and mutants are those of the project of the method that the test is measured with. What the test also runs in other projects isn't compared.
- A flaky line or mutant of another test can break a condition without the change being at fault. Names in `attempt_checks.detail` help to look at it.
- Coverage and the mutation score of the attempt are recorded as for every task, and decide nothing here.

Saved in: `attempts.outcome`, and `attempt_checks` with a row for each condition. Decided by: `TestChangeRules.Outcome`.

### group-outcome

**When is a group of tests smaller without a loss?**

1. `ValidationFailed`: the code didn't compile, or no test ran.
2. `FailedEvidencePositive`: not every test [passes](#passed), and the group is smaller.
3. `ValidationFailed`: not every test passes, and the group isn't smaller.
4. `ValidatedLowImpact`: every test passes, and at least one of the conditions below doesn't hold.
5. `ValidatedImpactUnknown`: every test passes, no condition is broken, and at least one couldn't be looked at.
6. `ValidatedEvidencePositive`: every test passes, and all conditions hold.
7. **`group-smaller`:** the tests of the group that are still there and all new tests are together fewer test methods than the group had.
8. **`other-tests-kept`:** every other test of the project is still there, with the same code.
9. **`only-test-class`:** no code or project file but that of the group changed.
10. **`lines-kept`:** every line of production code that the tests ran before is still run.
11. **`mutants-kept`:** every mutant that was killed before, or that made the tests run too long, still is.

- Three tests that become one with three cases are fewer methods and not fewer cases. So three numbers are saved beside the conditions, and decide nothing: `test-cases` of the group, `test-file-lines` (without empty lines), and `running-time-ms` of the group, which differs between two runs of the same code.
- An attempt without tests in place of the group can succeed, when every test of it can go.
- What a test told its reader isn't measured, and neither is code without mutants: a check that no mutant notices can go unseen.
- What is said about lines, mutants and flaky tests under [smell-outcome](#smell-outcome) is true here too.

Saved in: `attempts.outcome`, and `attempt_checks` with a row for each condition and number. Decided by: `TestGroupRules.Outcome`.

## Tasks

A task is what models and agents are asked to do. It says what it works on, what makes one of those eligible,
what an attempt may change, and when it succeeded. Each is defined once, in `TestMap.Experiments/Tasks`,
and a config only [picks it by its name](../CONFIG.md#tasks). So success means the same in every study, and for models and agents.

The name is saved with each experiment, each item of it, each thing that was looked at, each saved list and each
row of the results, always as `task`.

### add-tests

**Write a test for a method that its existing tests don't check completely, or the first test of one that has none.**

- **Works on:** a method.
- **Can be chosen:** A method that [candidate-method](#candidate-method) looks at, that has a [gap](#gap) or, when the config asks for it, is [untested](#untested-method), and that [eligible-method](#eligible-method) lets through.
- **An attempt may change:** Tests: new ones, or more in an existing test class. A model's answer can only add. An agent is told not to remove tests or change unrelated production code, and nothing stops it: the results count the production files it changed.
- **It succeeded when:** Every test passes, and coverage or the mutation score got better: [outcome](#outcome) in an experiment, and [acceptance](#acceptance) in `generate-tests`.
- **Settings for choosing that it uses:** `CandidateSelectionStrategy`, `MinCoverageThreshold`, `MaxCoverageThreshold`, `CandidateGaps`.
- **In:** experiments and `generate-tests`.

Decided by: `AddTestsTask`.

### remove-smell

**Change an existing test so that a test smell goes away, and everything that it checks stays.**

- **Works on:** a test.
- **Can be chosen:** A test with one of the smells that `CandidateSmells` names, that [smell-candidate](#smell-candidate) lets through.
- **An attempt may change:** That test and its test class. A model's answer takes the place of the test, and can add helper methods and further tests. An agent is told to leave everything else alone, and `only-test-class` says whether it did.
- **It succeeded when:** Every test passes, the smell is gone, and no test, covered line or killed mutant is lost: [smell-outcome](#smell-outcome).
- **Settings for choosing that it uses:** `CandidateSmells`.
- **In:** experiments only.

Decided by: `RemoveSmellTask`.

### reduce-tests

**Make a group of tests smaller, some of which add nothing to the others, by removing, merging or parameterizing them.**

- **Works on:** a group of tests.
- **Can be chosen:** A group of tests of one class that [test-group](#test-group) makes of the [redundant tests](#redundant-test).
- **An attempt may change:** The tests of the group, and helper methods of their class. A model's answer takes the place of the whole group. An agent is told to leave everything else alone, and `other-tests-kept` and `only-test-class` say whether it did. The approach `Deletion` asks no model: it takes out the tests that can go, once for each group, for comparison.
- **It succeeded when:** Every test passes, the group has fewer tests, no other test changed, and no covered line or killed mutant is lost: [group-outcome](#group-outcome).
- **Settings for choosing that it uses:** .
- **In:** experiments only.

Decided by: `ReduceTestsTask`.

## Known failure messages

Read from top to bottom. The first row with a message in the log wins, in any letter case.

| Stage | Category | Messages |
|---|---|---|
| `infrastructure` | `docker_engine_failure` | `Cannot connect to the Docker daemon`, `error during connect`, `The system cannot find the file specified`, `no such host` |
| `build` | `build_time_limit` | `Time limit reached: build-` |
| `test` | `test_time_limit` | `Time limit reached: tests` |
| `restore` | `package_restore_failure` | `NU1101`, `NU1102`, `NU1301`, `NU1302`, `NU1303`, `NU1304`, `Unable to find package`, `Unable to load the service index`, `Response status code does not indicate success: 401`, `Response status code does not indicate success: 403` |
| `build` | `image_dependency_missing` | `mono: command not found`, `mono: not found`, `msbuild: command not found`, `xbuild: command not found`, `nuget: command not found`, `No such file or directory: mono` |
| `build` | `platform_mismatch` | `NETSDK1100`, `NETSDK1136`, `WindowsDesktop`, `UseWPF`, `UseWindowsForms`, `Microsoft.NET.Sdk.WindowsDesktop` |
| `build` | `sdk_or_workload_missing` | `MSB4019`, `NETSDK1147`, `The SDK '`, `Workload installation failed`, `was not found. Install the`, `It was not possible to find any installed .NET SDKs` |
| `build` | `compilation_failure` | `Build FAILED.`, `: error CS`, `: error MSB`, `: error NU`, `CSC : error` |
| `test` | `test_execution_failure` | `Test Run Aborted`, `The active test run was aborted`, `No test is available`, `testhost`, `Could not find testhost` |
| `coverage` | `coverage_collection_failure` | `Could not find data collector`, `XPlat Code Coverage`, `Unable to find a datacollector with friendly name`, `coverage` |

## Versions

Each group has a version, which goes up when one of its rules decides differently. Every run and every experiment is saved with all of them, as `rules_version` in `test_runs`, `experiment_runs` and the manifest beside the results. An experiment has the version of its task too, and can't go on when that has changed. A run of tests doesn't, because a task changes nothing about it.

| Rules | Version |
|---|---|
| Finding tests | `tests-4` |
| Environment | `environment-10` |
| Choosing methods | `selection-7` |
| Results | `outcome-5` |
| The code analysis | `analysis-1` |
| [Assertions and how strong they are](../ASSERTIONS.md) | `strength-1` |
| The task [add-tests](#add-tests) | `add-tests-3` |
| The task [remove-smell](#remove-smell) | `remove-smell-1` |
| The task [reduce-tests](#reduce-tests) | `reduce-tests-1` |
