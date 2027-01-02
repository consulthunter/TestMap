# Plan: TestMap 4

Status: live plan · last checked 2027-01-01 at 9e53cfc · left: in step 4 the rest of the images, most of step 5, the rest of step 6, and steps 7 and 8

Approved on December 27, 2026. The steps are the sub-issues of
[#35](https://github.com/consulthunter/testmap/issues/35), which says how far each one is. This page has the
reasons and the design.

## The short answer

TestMap 4 makes a study cheaper to run and easier to check.

1. **Take things out first.** What nobody reads makes every later step larger.
2. **One saved image for each repository,** built the way the project's own CI builds it. Then nothing is
   downloaded or compiled twice, and an outage of the network no longer spoils results.
3. **Rules that can be looked up.** For every repository, a record says which system, SDK and command were used and
   where that came from.
4. **Runs that pause,** by hand or in an outage, and go on later without losing results.
5. **Fewer settings, and pages written from the code.**
6. **TestMap as an image,** so that a new user needs only Docker.
7. **More than adding tests:** other methods to start from, and tasks such as removing a test smell or showing a known
   bug.

Stopping after step 3 already leaves a smaller TestMap that is easier to install. Stopping after step 5 leaves one
that no longer builds everything twice.

## After the review of December 29, 2026

Twelve parts of TestMap were compared with what they are for: how tests and methods are labelled, traced and shown in
prompts, how agents run, what runs share, and where the analysis lives. Five go, and the others change. That adds
issues to steps 2, 4, 5 and 6. A second review looked at the tables of the database, and adds issues to step 4. The
order, with the plan's own #99, #100 and #101 in it. Rows 6, 11, and 14 to 17 came on December 30, for more kinds of
methods and tasks:

| | What | Issue |
|---|---|---|
| 1 | remove the experiment extras in prompts | [#106](https://github.com/consulthunter/testmap/issues/106) |
| 2 | save calls in one go, and take out what nothing in the database reads | [#113](https://github.com/consulthunter/testmap/issues/113), [#114](https://github.com/consulthunter/testmap/issues/114) |
| 3 | test frameworks and test projects from the project itself, beside the small runner | [#107](https://github.com/consulthunter/testmap/issues/107), [#99](https://github.com/consulthunter/testmap/issues/99) |
| 4 | right links from tests to methods, and types told apart | [#108](https://github.com/consulthunter/testmap/issues/108), [#115](https://github.com/consulthunter/testmap/issues/115) |
| 5 | the tables: links that are checked, rows that stay, mutants, attempts and selections | [#116](https://github.com/consulthunter/testmap/issues/116) to [#120](https://github.com/consulthunter/testmap/issues/120) |
| 6 | every test that kills a mutant, one definition for each task, and mutation gaps | [#139](https://github.com/consulthunter/testmap/issues/139), [#140](https://github.com/consulthunter/testmap/issues/140), [#141](https://github.com/consulthunter/testmap/issues/141) |
| 7 | one database for each repository | [#100](https://github.com/consulthunter/testmap/issues/100) |
| 8 | close the gaps with shared files, and then repositories side by side | [#109](https://github.com/consulthunter/testmap/issues/109), [#101](https://github.com/consulthunter/testmap/issues/101) |
| 9 | one function that measures a patch | first part of [#27](https://github.com/consulthunter/testmap/issues/27) |
| 10 | agents in the repository's own image | [#59](https://github.com/consulthunter/testmap/issues/59) |
| 11 | methods that no test reaches yet | [#142](https://github.com/consulthunter/testmap/issues/142) |
| 12 | the generator and the experiments as projects of their own | second part of [#27](https://github.com/consulthunter/testmap/issues/27) |
| 13 | the export for the analysis, and then the analysis in its own repository | [#110](https://github.com/consulthunter/testmap/issues/110) |
| 14 | removing test smells | [#143](https://github.com/consulthunter/testmap/issues/143) |
| 15 | redundant tests: find them, and then merge or remove them | [#144](https://github.com/consulthunter/testmap/issues/144), [#145](https://github.com/consulthunter/testmap/issues/145) |
| 16 | known bugs, and tests that show them | [#146](https://github.com/consulthunter/testmap/issues/146), [#147](https://github.com/consulthunter/testmap/issues/147) |
| 17 | tests prepared for a pull request to the original repository | [#148](https://github.com/consulthunter/testmap/issues/148) |

Rows 1 to 6 change prompts, examples, which methods can be chosen or what is saved, so they come before any study with
version 4. Rows 2 to 6 also come before #100: a saved database is used again only while its layout is the same, so
each later change of the layout means collecting every repository again.

Rows 11 and 14 to 16 aren't needed for a study that adds tests to methods that have some. They can move: finding
redundant tests (#144) needs only row 6. The tasks need rows 6 and 9, and known bugs also row 7.

## Version 3 and version 4

- `dev` is version 3, and takes only fixes that a running study needs. `v4` is this plan. A fix goes into `dev`
  first, and `dev` is then merged into `v4`, never the other way round.
- **Results from the two are never mixed in one study.** Version 4 runs tests on another .NET version and counts
  some things differently.
- Version 4 doesn't open a version 3 database, and its analysis refuses version 3's result files and says which
  version reads them. That is what makes the removals cheap: nothing has to be converted.
- Both can be on one machine. Version 4's images and containers have names of their own
  ([setup](../SETUP.md)).

## Step 1: Groundwork (built)

- Names of its own for images and containers ([#36](https://github.com/consulthunter/testmap/issues/36)).
- Exact versions of .NET, Stryker and the coverage tools
  ([#37](https://github.com/consulthunter/testmap/issues/37)). Without them, an image built next month can create
  other mutants.
- .NET 10 alone is enough to load a project, also when its `global.json` asks for an older SDK
  ([#38](https://github.com/consulthunter/testmap/issues/38)). An older SDK is needed only to *run* tests, and that
  happens in a container.

## Step 2: Smaller (first part built)

| Out | Why |
|---|---|
| the risk score ([#39](https://github.com/consulthunter/testmap/issues/39)) | no config in the repository chose methods by it |
| the flaky scoring ([#40](https://github.com/consulthunter/testmap/issues/40)) | nothing called it. Step 4 has the replacement |
| tracing assertions to the method under test ([#41](https://github.com/consulthunter/testmap/issues/41), [#42](https://github.com/consulthunter/testmap/issues/42)) | the mutation score answers its question better. A count and a label for each test take its place: [assertions](../ASSERTIONS.md) |

### Second part: the experiment extras ([#106](https://github.com/consulthunter/testmap/issues/106))

Five parts are left from earlier prompt experiments. They repeat what the code and its measurements already say, and some of what
they say is wrong.

| Out | Why |
|---|---|
| test categories | they come from words anywhere in the test's class or path, so one word labels all tests of a class |
| test intent | the test's name with spaces, and one fixed sentence |
| method intent | one fixed sentence for each branch, which a model reads in the code itself |
| the evidence package | nothing calls it, so turning it off in an experiment changes nothing |
| context resolution | its example calls a constructor without arguments, also when there is no such constructor. The real signatures stay |

## Step 3: Rules and database (built)

**Rules** ([#43](https://github.com/consulthunter/testmap/issues/43), built). TestMap had 166 rule definitions and
saved a record for every decision. No guide mentioned them, "a mount was created" counted as much as "this test was
accepted", and no analysis read them. Fifteen were left, on [one page](../reference/rules.md), in this shape:

1. **The same order for every question about the environment:** the project's CI, then its files, then a default.
   Step 4 added the reading of the CI.
2. **Every answer says where it came from,** for example: SDK 8.0.100, from `global.json`, line 3. One small record
   for each repository, in `environment_records`.
3. **Each rule is one function with its description beside it,** and the page is written from those. So it can't be
   out of date.
4. **Rules that decide about results** (which methods can be chosen, when a test is accepted, how a failure is
   sorted) are on the same page. The rows they decide about have a reason, and a run saves the versions of the rules.
5. **Everything else is code** and needs no record.

What is picked didn't change with it.

**Database** ([#44](https://github.com/consulthunter/testmap/issues/44)). One new layout in place of the chain of
migrations, with only the tables that something writes and reads: 34, where version 3 has 44.
[The page about them](../reference/database.md) says who reads each.

## Step 4: Images

This is the largest step. **Today** one image serves all repositories, and every container starts without
packages, so each one downloads and compiles everything again. An experiment also repeats the whole collection,
mutation testing included, each time it starts.

### Read the project's CI first ([#45](https://github.com/consulthunter/testmap/issues/45), built)

"Do what the project does" replaces a guess, and anyone can check it. Reading the workflow files of the 34
repositories in `TestMap/Data/evaluation.yaml`, at their commits and without running anything, shows:

- 29 run their tests in GitHub Actions, and in 24 of them `dotnet test` stands in the workflow itself.
- 10 ask for an older SDK than the one TestMap uses.
- 6 test only on Windows, though no project file of theirs asks for it.

So CI is a good guide for the SDK and the command, and a poor one for the system. The rules:

- Linux when CI tests on Linux. When CI has only Windows and the project files don't need it, try Linux first and
  write that down.
- **Picking the wrong job is the main risk.** A job counts only if it runs test projects that TestMap has found
  itself, and has no filter that picks a few tests.
- Follow the repository's own second files and actions. Leave out scripts, other CI systems and other people's
  shared workflows: the project's files are the fallback for those.

[The rule](../reference/rules.md#ci-job) finds such a job in 25 of the 34. For the other 9, the record says why:

- four have no GitHub Actions workflow (in one of them, TestMap finds no test project either),
- four run no `dotnet test` that can be read: one only builds, and the others use a script, another coverage tool or
  a shared workflow,
- one runs its tests in a loop of the script.

**A job that runs only some of the test projects is followed too,** and the one that runs the most comes first.
TestMap [counts them](../reference/rules.md#ci-test-projects) and warns: in 3 of the 25, the job runs 2 of 3, 1 of 2
and 1 of 4. The baseline still runs every test project, the others with that job's settings too.

The configuration and the filter of the job go into the baseline run of the whole repository. The SDK
decides what goes into a repository's own image.

### One image for each repository and commit ([#46](https://github.com/consulthunter/testmap/issues/46))

- It holds the .NET version the project asks for, the older runtimes its tests target, its packages, its source
  and the compiled output.
- Stryker and TestMap's own tools are a thin layer on top, so a new version of them replaces only that layer.
- **It is checked by running the tests three times without a network.** It is kept only if every run finds the same
  tests. Where only the names of cases change, the same test methods are enough.
- A test that passes in one of these runs and fails in another is **flaky**
  ([#50](https://github.com/consulthunter/testmap/issues/50)). There is no score. The list for a repository is built.
  Tests that fail rarely slip through, so a paper should say "flaky in three runs".
- **Left in #50:** a generated test also runs three times, a known flaky test isn't blamed on it, and a setting for the
  number of runs. The first two come with or after #49.
- GitBug-Actions (MIT) gave the idea of a saved container that runs offline. No code comes from it: at commit
  `7a528d1d2b1adb825b9f6dfa328eb02ba9fe54da`, its step for running .NET offline is empty.
- Windows-only repositories keep the present way at first.

**Real images have been built, but not from the five repositories of the trial yet.** On December 29, 2026, on a Linux
machine, `collect-tests` made and kept images of
[the example repository](https://github.com/consulthunter/TestMap-Example) and of three made-up projects:

| Project | What it tries | Result |
|---|---|---|
| the example | SDK 8, no package for coverage | 6 tests, coverage 85 %, mutation score 22.2 % |
| four .NET versions | SDK 9.0.100 from `global.json`, tests for .NET 6, 8 and 9 | installed side by side, the SDK of the base image is gone, and each test runs on its own .NET |
| NUnit with `[Random]`, MinVer | names that change, a version from the git history | kept by its methods, version right |
| failing tests | tests that need a network, fail always, or fail now and then | kept; Stryker refuses when half of the tests fail |

- **No restore, build, test, coverage or mutation run asked for the network again.**
- Docker's cache kept the finished stages. The example took 2 min 18 s the first time, 28 s of that for Stryker.
- The example's image adds 1.1 GB to Microsoft's: 0.6 GB for the second SDK, 0.3 GB for Stryker and the tools, and
  0.2 GB for packages, source and output. Docker shares the layers with an SDK between images that have the same ones.

A project without a coverage package runs its tests twice. The check counts each test once, and the database still
gets both results ([#90](https://github.com/consulthunter/testmap/issues/90)).

**On Docker Desktop for Windows,** the example gives the same, also with .NET downloaded by Microsoft's script:

- Coverage and the mutation score are the same as with the shared image. The tests now run on .NET 8, their own version,
  where the shared image runs them on .NET 10.
- Docker Desktop reports 2.98 GB for the image. Building it took 85 seconds the first time, and 4 seconds in a later
  run.
- That later run first restored and built again. The source archive held the number of TestMap's process, so it was
  never the same twice. Now it is.
- One mutant that never ends counts as killed in one run and as timed out in another. That depends on how many
  processors the container has, not on the image, and the score counts both the same.

A small repository with a CI workflow was tried later. It was built by its workflow, and its image was kept.

To build one yourself, start with a config of its own, whose target file is `TestMap/Data/example.yaml` and whose log, temp
and output folders are new and empty. No other experiment may be running. Then:

```powershell
docker build --label testmap.version=4 -t testmap4/validation-sdk-all:latest -f .\TestMap\Docker\validation\linux\Dockerfile .\TestMap\Docker\validation
dotnet run --project .\TestMap\TestMap.csproj -- collect-tests --config .\TestMap\Config\first-image.json
docker images --filter label=testmap.role=repository-image
```

It worked when `image-check.json` in the output folder says `"kept": true` with three runs, and the database has test
results, coverage and a mutation score.

**It changes what is measured:** tests run on another .NET version, and other repositories may qualify. That is why
[a trial with five different repositories](https://github.com/consulthunter/testmap/issues/47) comes before
anything is built on it.

### Keep it and use it again ([#48](https://github.com/consulthunter/testmap/issues/48), [#49](https://github.com/consulthunter/testmap/issues/49))

**Built** (#48): [saved images](../SETUP.md#saved-images). A second run on the same commit builds nothing.

**Built** (#49): [experiments from a saved image](../SETUP.md#experiments-from-a-saved-image). Everything on Windows still uses the shared image.

Tried on December 29, 2026, on Linux, with the example repository and a stand-in for the model that always answers. An
experiment was killed during the mutation run of an attempt. The next start built nothing, repeated no baseline, and was at
the attempt that was open after 16 seconds. No agent and no real model has run this way yet.

- The name holds the repository, the commit, and a fingerprint of the .NET image and the recipe. The commit never
  changes, so only a new .NET image or a new recipe retires an image.
- A file beside the targets lists every image with its id, size, date and number of tests, and every attempt
  records the id of the image it ran on ([#67](https://github.com/consulthunter/testmap/issues/67)).
- An experiment uses the image that matches. If there is none, it is built. If the fingerprint is another one, the
  run stops and says so, unless a rebuild is allowed.
- Containers work on a copy inside the image, and only the files that an attempt changed go in.
- The results of the collection are used again when commit, image, tools and settings are the same.
- Saving stops at a size limit, and `testmap images prune` removes only TestMap's own.

A saved image also protects a study when a package is withdrawn later. Images of other people's repositories
don't go into a public registry, since that would hand out their code and packages. They can be written to a file.

### The shared images ([#51](https://github.com/consulthunter/testmap/issues/51))

GitHub builds them when something under `TestMap/Docker/` changes, and `setup` downloads exactly those. The agent
images stay private until the licenses of the tools in them have been checked.

### A plan and a small runner ([#99](https://github.com/consulthunter/testmap/issues/99))

After #49. **Today** the runner in every image is a Python program that also decides which solution a name means, which
coverage tool comes next and which project to mutate. TestMap knows the projects, so it will decide, and write the
steps down before anything runs:

```json
{"steps": {"mutation": [{
  "command": ["dotnet", "stryker", "--solution", "Example.slnx", "--concurrency", "4"],
  "folder": ".",
  "limit_minutes": 120,
  "results": ["mutation/**/mutation-report.json"]}]}}
```

That is a sketch, not a decided format. `run.py mutation` runs the step, and saves exit codes, times and logs.

- **Python and not bash,** so that one file works on Linux and Windows. Both images have Python already. It uses the
  standard library only.
- **The plan and the script go into a container when it starts.** In the image, each change of a step would make a new image.
- **The tools that merge coverage and Stryker are a layer each,** on the image that passed its check. A new Stryker
  then leaves everything else as it was.
- **CI first, then the project files, then TestMap's code analysis,** for these choices too, each saved with its source.

| Choice | How |
|---|---|
| what to test | each test project once: one solution that holds them all, or else what CI tests and then what that left out |
| which coverage tool | the one CI names, or else the one in the project's packages; the other one only when that gives no file |
| what to mutate, whole repository | each source project once, with the test projects that reference it |
| what to mutate, one generated test | the project that holds the method, and an error when it isn't there |

**It changes what is measured:** a test project in two solutions counts once, and a test project whose coverage tool
differs from its neighbors' gets its coverage too. So the old and the new way run on the same commits first, and each
difference is explained.

### Test frameworks and test projects ([#107](https://github.com/consulthunter/testmap/issues/107))

Beside #99, which needs the list of test projects. **Today** an attribute's name is looked up in a list that every config
repeats. `Theory` is in it for NUnit and for xUnit, so an xUnit class can be saved as NUnit. An attribute that isn't in the
list is no test, and a test project whose packages come from an imported file isn't one either.

- Roslyn knows the attribute's class, what it derives from and its package. MSBuild knows the finished project, with
  every imported file. TestMap asks those two, and **the list leaves the configuration.**
- The framework is decided for each test, not for a whole class.
- The tests that ran in the check of the image are the control: what ran and wasn't found is listed.
- Names are the fallback for a project whose packages don't load, and the record says so.

### From a test to its method ([#108](https://github.com/consulthunter/testmap/issues/108))

Built, after #107 and before #100, because a changed analysis means collecting again. Links through direct calls held up.
**A call through an interface was linked to every class that implements it,** and counted as much as a direct one. How it
works now is in [Measurements](../components/measurements.md#links-from-tests-to-methods).

- What the compiler knows about the object often leaves one class. When several are left, the link is only **possible**,
  and never becomes an example while there is a better one.
- After mutation testing, the tests that ran a method's mutants show whether a link is right.
- How a link was found takes the place of "grounded" and of the confidence number: direct, through a helper, or possible.
- The setting for how to look for examples goes, since it can't change an experiment.

### The tables of the database

Before #100. The tables are mostly the right ones, and little ties them together. **SQLite checks 26 links between
rows, and another 53 columns hold an id that nothing checks.** Of the 34 tables, 4 stay, 23 change, 4 become two, and
3 go. With four new ones that makes 33.

- **Saving calls** ([#113](https://github.com/consulthunter/testmap/issues/113)), built. Each call was searched for in
  the whole table before it was saved. Now the calls that are known are read once for each project, the new ones are
  compared with them in memory, and all are saved together. Choosing methods reads all calls once, not three times
  for each method. Searches by member, by called member and by report have an index. Where two example tests are
  equally good, the one whose call was saved first was still taken, until #108 gave the choice its own rule.
- **What nothing reads** ([#114](https://github.com/consulthunter/testmap/issues/114)), built. One table and 34
  columns are gone, and 15 more that only repeated what `projects` says. Two of the columns held Stryker's whole
  report and were more than half of a made-up study's database. The report is a compressed file of the run now. Columns
  that nothing reads and that stay are listed with a reason in
  [the database page](../reference/database.md#columns-that-nothing-reads).
- **Types told apart** ([#115](https://github.com/consulthunter/testmap/issues/115)), built. `Result` and `Result<T>` in one
  file shared a row, and so did inner classes with one name. Now a type is saved and looked up by the compiler's id.
  Metrics, coverage, test results and the list of tests that ran go to the right one of them.
- **Links and doubles** ([#116](https://github.com/consulthunter/testmap/issues/116)), built. Every id is a checked link,
  unknown is empty, and a second row for the same thing is refused. From a mutant to its method, coverage and test
  results, a query uses ids only. Paths start at the top of the repository.
- **Rows that stay** ([#117](https://github.com/consulthunter/testmap/issues/117)), built. A row without an attempt is
  never changed by one. What an attempt adds carries its id. Before, an attempt changed the text and metrics of types, the
  smells and the number of calls.
- **Mutants** ([#118](https://github.com/consulthunter/testmap/issues/118)), built. Each mutant once, its status for each
  report, and the tests that reached and killed it, for every attempt. A mutant is known by its place in the method, so
  neither Stryker's number nor a line added above the method matters.
- **One table for attempts** ([#119](https://github.com/consulthunter/testmap/issues/119)), built. It says whether a
  model or an agent made it. Two more hold its steps and the tests it wrote. An attempt is saved before it starts, and
  every row that it adds has a checked link to it. #27 then joins the code.
- **Selections** ([#120](https://github.com/consulthunter/testmap/issues/120)), built. Every experiment keeps its own,
  with the reasons. Only the repository's baseline counts when methods are chosen, so a second experiment chooses like the
  first. A saved list of methods is a file for each repository, which works with any database of the same commit.

A database that an earlier build of version 4 made is refused and not converted, since no study has run with
version 4.

### Candidates and tasks, before a collection is kept

After the tables and before #100, built. Before, a method qualified by its line coverage alone, and mutants only changed the
order.

- **Every test that kills a mutant** ([#139](https://github.com/consulthunter/testmap/issues/139)), built. Before, Stryker stopped at the
  first failing test, so the saved list of killing tests was incomplete, and redundant tests couldn't be found from it. A
  run of all tests took 9 % longer on the repository that was measured, and about two in a hundred are still missing.
- **One definition for each task** ([#140](https://github.com/consulthunter/testmap/issues/140)), built: what it works on, what
  makes one eligible, what an attempt may change, and when it succeeded. Adding tests is the first one and stays as it is.
  The layout has room for a test, a group of tests or a bug, where only a method fitted before.
- **A config picks a task by its name** and can't change what success means. An experiment has one task, fixed when it
  starts. `generate-tests` has one for each run, and adds tests when nothing is set.
- **Mutation gaps** ([#141](https://github.com/consulthunter/testmap/issues/141)), built. A method whose lines are all
  covered, but whose mutants survive, can be chosen too. A config says which gaps count: coverage, mutation, or
  both, which is the default. Only coverage stays close to how version 3 chooses.
- **The draw** has a seed, and can take a number of methods from each group. A method with both gaps counts once, in the
  coverage group, and both are saved. Every experiment saves its list with these settings, and one that goes on with others
  is refused.

### One database for each repository ([#100](https://github.com/consulthunter/testmap/issues/100))

After #99, #107, #108, the tables and the candidates and tasks above, built, and run for real on the example repository. Before, the database of a
repository held what was collected from it and what an experiment did with it, in the output folder of the run. So a study
with a new output folder collected everything again.

- What is collected goes into a [database of its own](../SETUP.md#saved-databases), kept with the saved image. **Once it is
  complete, nothing writes to it.** Each experiment works on a copy, so its attempts can't change what the next study starts
  from.
- Its [key](../reference/rules.md#collection) covers everything that can change a result: commit, image and layers, steps,
  tool versions, settings, rules, database layout, and the version of the code analysis, `analysis-1`. When one differs,
  the repository is collected again, and the log names it. The build of TestMap isn't in it any more.
- The time limits aren't in it: a limit only takes a result away, and a collection that lacks one isn't kept.
- It is about whole repositories. To collect only what changed isn't planned here.

## Step 5: Runs

- **An event file** ([#52](https://github.com/consulthunter/testmap/issues/52)), with one line for each thing that
  happens. Everything else that wants to know about a run reads this file, never the database or the text log. So it
  can't get in the way, and doesn't break when a message is reworded.
- **Pause** ([#54](https://github.com/consulthunter/testmap/issues/54)): the running item finishes and nothing new
  starts. TestMap also pauses by itself when Docker, the network or a model server is gone, or the disk is nearly
  full.
- **An item that an outage hit is not a result** ([#53](https://github.com/consulthunter/testmap/issues/53),
  [#72](https://github.com/consulthunter/testmap/issues/72)). It becomes `Interrupted` and runs again.
- **Messages when a run needs someone** ([#55](https://github.com/consulthunter/testmap/issues/55)), from a separate
  command that reads the event file. It never opens an issue by itself.

Pausing gets cheap only with step 4, since a restart repeats the collection until then.

### Files that two runs share ([#109](https://github.com/consulthunter/testmap/issues/109))

**Built.** Since #49, attempts work on a copy in the image, and four gaps were left:

- **A run has its checkout and its database for itself until it ends,** with every command. The lock used to be held only while the repository was
  cloned. A second run stops and names the first. The system lets go of the lock when a process ends, so a crash blocks nobody.
- **Each repository writes its results to files of its own,** and they are joined when it has ended. Rows of a run that was stopped
  are joined by the next one. Reports that get one row for each repository are written by one run at a time.
- **The manifest is replaced in one step,** so a crash can't leave half a file.
- **`generate-tests` works in the repository's own image,** and its checkout is unchanged afterwards. The tests are in a branch and in a
  patch file. Only a repository without a test project still uses the shared image, because its own is built around tests.

### Repositories side by side, mutation testing alone ([#101](https://github.com/consulthunter/testmap/issues/101))

**Built.** The number of repositories at once times the number of Stryker sessions could be 20 or 30, and nothing checked the
machine.

- Stryker works out each mutant's time limit from an unchanged run of the tests. When the machine gets busier after
  that, a mutant that would have survived can run out of time. A timeout counts as detected, so **a busy machine can
  raise a score.**
- So mutation testing runs alone, with the same sessions and limits for the baseline and every attempt. Model calls,
  clones and analysis go on meanwhile. Builds and tests wait.
- Everything else runs side by side, within one budget of processors and memory for all containers.
- **Agents have processors of their own,** which mutation testing never uses. They build and run tests in their own containers,
  and couldn't wait without losing time of their attempt.
- **It costs time:** an experiment mutates after most attempts, and the other repositories wait for that.
- What a container may use is part of what an experiment was measured with. The rule is [machine](../reference/rules.md#machine),
  and `container-runs.csv` shows what ran beside what.

## Step 6: Use

### One way to measure a patch, and two projects ([#27](https://github.com/consulthunter/testmap/issues/27))

A model's attempt and an agent's attempt were run, saved and written to the results by separate code. That is how
they came to differ in what counts as passed ([#86](https://github.com/consulthunter/testmap/issues/86)), which is
[one rule](../reference/rules.md#passed) now.

1. **One function measures every patch. Built.** It doesn't know who wrote it. It reads the code, builds the test project,
   runs its tests with coverage and mutation testing, and compares them with the run before. `generate-tests` uses it too.
   An agent's attempt now says [what kind of failure](../reference/rules.md#failure-kind) it ended in, as a model's does.
   Only the rows of the result files are still put together in two places, because an agent can add several tests.
2. **The generator and the experiments are projects of their own. Built.** They stay in this repository, because they change
   together. The generator (`TestMap.Generation`) gets a task and gives back a patch, what it used, and a log. The harness
   (`TestMap.Experiments`) chooses, measures, sorts and saves. Both stand on `TestMap.Core`, which has the code analysis, the
   test runs and the database, and `TestMap` keeps the commands. The generator works without a database and without the
   harness, and a test checks that. Another test hands one patch in as a model's and as an agent's, with the same result.
   Models and agents are still saved and written to the result files by separate code, for the reason above.

**Repairs see only what the build and the tests say,** as an agent does, and the chain ends with the first attempt that passes.
Built: [the rule](../reference/rules.md#repair). Showing them coverage and the mutation score is a setting, for generating tests
outside a comparison, and `generate-tests` has it on by itself.

### Agents in the repository's own image ([#59](https://github.com/consulthunter/testmap/issues/59))

**Built for Claude Code, Codex and mini-swe-agent.** All three were tried on small repositories with .NET 8 and .NET 10, with a
stand-in for the model's server. No real model was asked yet, and Docker Desktop on Windows wasn't tried. Aider, Copilot, Gemini and OpenHands still have
images with their own .NET and work in the checkout on the host, so they can test in another environment than the one they are
judged in.

- **One image holds the tools with fixed versions,** and Docker connects it read-only to a container of the repository's
  image. No agent needs an image for each repository.
- **Only a patch comes out,** and it is measured like any other. New source files in a folder that git ignores are part of it
  ([#65](https://github.com/consulthunter/testmap/issues/65)).
- **No network except the model,** through a proxy on the host, and no search of the web by the model's server. It holds the keys and counts the tokens of models and
  agents in the same way.
- **No commits after the pinned one.** The checkout has the whole history, and the container gets a copy that ends there.
- The other agents follow one at a time, when a study needs them.

The Agent Client Protocol isn't the base: not every tool has it, and counting tokens is still a draft in it.

### Settings, commands and docs

**Settings** ([#56](https://github.com/consulthunter/testmap/issues/56)), in this order: remove what no config
changes, refuse unknown names, and only then a new shape. That is one file for the machine, which isn't in git, and one
for the study, without a folder path in it. Agent tools are tools times models, not one entry for each pair:

```yaml
# a sketch, not a decided format
targets: evaluation.yaml
candidates: 12
models:
  small: {provider: custom, model: <name>}
  large: {provider: openai, model: <name>}
llm: {models: all, budgets: [pass-at1, pass-at1-repair-at5]}
agents:
  - {tools: [openhands, aider], models: all}
  - {tools: [codex], models: [large]}
agent_minutes: 45
```

A setting for how many of the test projects a CI job has to run may come here later. Today
[one is enough](../reference/rules.md#ci-job).

**Commands** ([#62](https://github.com/consulthunter/testmap/issues/62), one part of
[#27](https://github.com/consulthunter/testmap/issues/27)): one for each job, `mine`, `analyze`, `run`,
`generate` and `experiment`. The runner, which builds and tests in Docker, becomes a part of its own.

**Docs** ([#57](https://github.com/consulthunter/testmap/issues/57),
[#58](https://github.com/consulthunter/testmap/issues/58)): reference pages from the code, with a check that fails
when a page is out of date, and one page by hand for each part. Fewer settings come first, because each one needs a
description.

The pages are sorted by reader: `Docs/components/` for users, one page for each part, `Docs/reference/` for looking
things up, and `Docs/design/` for plans and reasons. All but the last are also a site
([how to build it](../../CONTRIBUTING.md#the-documentation)). It is published with version 4.0.0, from `main`, because
until then the released version is 3 and the pages describe 4. GitHub Pages deploys through a workflow, so that comes
with the release too.

**Export of a whole study** ([#104](https://github.com/consulthunter/testmap/issues/104)), after #99 and #100, so that others can
check what a paper says. `images export` writes one image, and the rest of a study is in several folders.

- **Full,** for an archive or for reviewers: images, databases, results, logs, settings and steps. On another machine, a check
  measures some of the saved tests again. It asks no model.
- **Public,** for a paper: commits, licenses, recipes, versions and measurements, without other people's code, folder
  paths or server addresses. Others build the images again from it. They can differ, for example when a package was
  withdrawn, and the export says so.
- The public one takes only what is on a list of allowed files and columns, so that something new stays out until someone has
  looked at it.
- **Still open:** whether it can hold the generated tests, since a changed test file also holds the project's own tests.

### The analysis in a repository of its own ([#110](https://github.com/consulthunter/testmap/issues/110))

`Analysis/` reads TestMap's databases directly, so each change of a table can break it, and it holds the analysis of one
study. TestMap gets a command that writes plain tables with a version, and the analysis reads only those.

- **The export is built:** `testmap export tables` ([what it writes](../reference/tables.md)). `Analysis/` reads such a folder
  wherever it reads databases, and gives the same numbers. Its list of allowed columns can serve the public export of #104 too.
- The new repository is private for now. It doesn't exist yet, and nothing has moved.
- **First to move:** the validation of what is mined, and the power analysis. They need nothing from version 4.
- **The rest** can follow, since the export has what it reads. #104 is for checking a study, and this one for calculating with it.
- The page about the result columns stays here, with a small command that sums up a run.
- The files stay in this repository's public history.

### More tasks

After the definition of a task (#140), and all but the search for redundant tests after the one function that measures a
patch. Each task has its own rule for success, because a number that goes up fits only the first one.

| Task | Works on | It succeeds when | Issue |
|---|---|---|---|
| add tests | a method | coverage or the mutation score goes up, and all tests pass | as today |
| the same, without tests to start from | a method that no test reaches | the same, reported by itself | [#142](https://github.com/consulthunter/testmap/issues/142) |
| remove a test smell | a test | the smell is gone, none is new, and no covered line and no killed mutant is lost | [#143](https://github.com/consulthunter/testmap/issues/143) |
| merge or remove redundant tests | a group of tests | the group is smaller, and nothing is lost | [#145](https://github.com/consulthunter/testmap/issues/145) |
| show a known bug | an issue and the code before its fix | a test fails before the fix and passes with it | [#147](https://github.com/consulthunter/testmap/issues/147) |

- **Methods without tests** start with those that have a test project. Gains from nothing are easier, so they are never mixed
  with the others in a result. Built: [which ones count](../reference/rules.md#untested-method) and
  [where the first test goes](../reference/rules.md#first-test). A method that tests run without a known link to one of them
  isn't one of these, and is counted by itself. A repository without a test project comes later.
- **Redundant tests** are first found without a model ([#144](https://github.com/consulthunter/testmap/issues/144)), from the tests that
  reached and killed each mutant. Built: [`testmap redundant-tests`](../components/measurements.md#redundant-tests). Coverage alone isn't enough: in [a study of 18 Java
  projects](https://mir.cs.illinois.edu/gyori/pubs/fse14reduction.pdf), making suites smaller by statement coverage lost up to
  20.5 % of the killed mutants. Being redundant belongs to a set: of two equal tests, only one can go.
  Then they are removed or merged ([#145](https://github.com/consulthunter/testmap/issues/145)). Built: the task
  [`reduce-tests`](../CONFIG.md#making-groups-of-tests-smaller), for models, agents, and a deletion without a model to compare them
  with, and [when a group is smaller without a loss](../reference/rules.md#group-outcome).
- **Test smells** need the guard in the table. [A study with Python and Java](https://arxiv.org/pdf/2506.07594) saw models add
  other smells, and often lose coverage. Built: [which tests can be chosen](../reference/rules.md#smell-candidate) and
  [when a smell counts as removed](../reference/rules.md#smell-outcome). Each condition has a row in `attempt_checks`. Which
  smells to start with is open: a config has to name them, after counting them in the repositories and looking at some by hand.
- **Known bugs** ([#146](https://github.com/consulthunter/testmap/issues/146)) come from
  [SWE-Sharp-Bench](https://arxiv.org/html/2511.02352v3): 150 tasks from 17 C# repositories, where agents write the fix. Here
  they write the test. [Multi-SWT-Bench](https://arxiv.org/pdf/2609.34752) does that for eight languages without C#. A bug
  counts only when its known tests fail before the fix and pass with it in TestMap's own image.

**Tests for the original repositories** ([#148](https://github.com/consulthunter/testmap/issues/148)). TestMap prepares a branch and a
text, and a person reads them and opens the pull request. TestMap never sends anything itself. That this is what "tests in the
upstream" means is an assumption.

## Step 7: Install

**TestMap as an image that uses the Docker of the machine**
([#60](https://github.com/consulthunter/testmap/issues/60)), with a compose file, one volume, and an `.env` file for
keys. No .NET, no package token, and no build.

- **Not Docker in Docker.** Every image would exist twice, it needs more rights, and Windows containers are out.
- When TestMap asks Docker for a folder, Docker looks on the machine and not in TestMap's container. So files are
  copied into agent containers and not connected: step 6 does that for agents, and step 4 for tests.
- A container that may use the machine's Docker controls that machine. Fine on your own, and not on a shared server.
  The docs have to say so.
- Installing without a container stays, for development and for Windows-only repositories.

## Step 8: Later

An agent that repairs an image that doesn't build ([#61](https://github.com/consulthunter/testmap/issues/61)). It may
change the recipe, never the project's code, and the three runs decide. Worth it only once it is known how many
repositories fail and why: a few common causes are cheaper to fix in the recipe.

## Decisions

| Decided on December 27, 2026 | |
|---|---|
| TestMap builds its own images | so that others can repeat a study with nothing else |
| The assertion labels | a count, and labels adapted from [Banik, Chowdhury and Shamim](https://arxiv.org/pdf/2606.18168) |
| Watching a run | part of step 5, not a program of its own |

| Decided on December 29, 2026 | |
|---|---|
| The split in [#27](https://github.com/consulthunter/testmap/issues/27) | the generator and the experiments become projects of their own, in this repository. The code analysis stays where it is |
| What repairs see | the build and the tests. Coverage and the mutation score only with a setting |
| The first agents | Claude Code, Codex and mini-swe-agent |
| The network of an agent | none, except the model through a proxy |
| The analysis | a repository of its own, private for now. What is mined and the power analysis move first |
| Databases of version 4 so far | not converted. The layout is changed in place until the first study |
| Attempts | one table for models and agents, before #100 |
| Which tests killed a mutant | saved for every attempt, not only for the baseline |
| Saved lists of methods | a file of the study, not tables |

| Decided on December 30, 2026 | |
|---|---|
| More kinds of methods and tasks | part of this plan, in the order of the table at the top |
| The task | picked by name in the config, for an experiment and for `generate-tests`. What success means stays in the code |
| The kinds of gap and the draw | settings. Both gaps by default |

**Not planned:** languages other than C#, and scores for choosing repositories.

## Not checked

- How long a real analysis takes to save its calls. The times above are SQLite's alone, on made-up rows.
- How much of an item's time goes into downloading and compiling.
- How many repositories build with the recipe of step 4. The trial will say.
- How tests behave on their own .NET version compared with .NET 10.
- An agent with a real model, a Python tool, and Docker Desktop with the image of the tools.
- How many of the bugs of SWE-Sharp-Bench replay in TestMap's images, and the license of its data.
- TestMap itself in a container. The design comes from its code and Docker's documentation.
