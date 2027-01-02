# Measurements

What TestMap's numbers mean, when a result counts as measured, and what an empty cell says. The rules below are
the ones in the code; each part names the classes that hold them.

Four things hold for every number:

- **It says what it is about.** An attempt, a test, a method, a source project and a repository are different
  units. The mutation score of a project stays a number about the project, also when one of its mutants sits in the
  method you look at.
- **Missing is empty and has a reason.** It is never zero. Zero means that TestMap looked and found nothing.
- **Failures are results.** An attempt that didn't compile, timed out or changed nothing has a row like any other.
- **An attempt is measured as a whole.** When an agent writes four tests, the change in coverage belongs to all
  four together, and none of them has a share of its own.

A rule that changes what a number means gets a new version name, and rows carry that name. Never put rows with
different names in one comparison.

## What an attempt counts as

[The rules](../reference/rules.md#results) say why a run failed, what an attempt counts as (`ValidatedEvidencePositive`
and the other labels) and when coverage or the mutation score got better. The same page has the environment that a
repository's tests run in and which methods can be chosen. Their versions stand together in `rules_version`.

**When every test passes** is decided by [one rule](../reference/rules.md#passed) for models and agents. A test that the
repository's own run skips too changes nothing. A new test that is skipped is no pass.

## Coverage

Version name: `coverage-integrity-v1`, in the report's `measurement_policy_version`.

### How it is collected

1. Each test project runs once, with the coverage tool that [coverage-tool](../reference/rules.md#coverage-tool) chose for
   it. Only where that leaves no coverage file, the tests run again with the other tool. **Then both results are stored.**
2. Only files written while that command ran count, so a file from an earlier run can't slip in.
3. Tests that fail don't stop it. What ran is covered.
4. Each test project leaves a file of its own, and those of all projects and tries are merged. The same file twice
   counts once. The order comes from what is in the files, because their names are other ones in each run and the number of
   branches depends on it.
5. TestMap writes `coverage/collection_<run id>.json`, which lists every try and how it ended. TestMap keeps
   the whole text on the coverage report.

Then TestMap reads the merged file, saves every class and method in it as it stands, and only after that looks
for the class and method in its own analysis. So nothing is lost when a match fails.

### How a report ends

| `measurement_status` | Meaning | Can be used |
|---|---|---|
| `Mapped` | every class and every method was matched | yes |
| `PartiallyMapped` | some were, and at least one method when the file has methods | yes, for the matched ones |
| `ParsedNoUsableCoverage` | the file was read and nothing in it could be matched | no |
| `ParsedNoData` | the file has no classes | no |
| `ParseFailed` | the file can't be read, or says that more was covered than there is | no |
| `ProviderUnavailable` | no collector could start | no |
| `CollectionFailed` | a try failed, no test results came out, or the list of tries is missing | no |
| `NoArtifact` | every try ended well and none left a coverage file | no |
| `MergeFailed` | the files couldn't be merged | no |
| `PendingAttribution` | saved, not matched yet. If it stays, the run stopped in between | no |
| `LegacyNotMeasured` | from a version without these rules | no |

**The exact rule for "can be used":** at least one class was matched, and, when the file has methods, at least one
method too.

### How a class or method ends

| `mapping_status` | Meaning |
|---|---|
| `Mapped` | one match |
| `Unmatched` | TestMap's analysis has no such class or method |
| `Ambiguous` | more than one fits, so none is chosen |
| `OutOfProject` | a class from outside the project |
| `ParentUnmatched` | a method whose class wasn't matched |
| `Unsupported` | the compiler made it, such as the body of a lambda, or its numbers contradict each other |
| `Pending` | not looked at yet |

Constructors match only constructors. `get_` and `set_` methods match their property or indexer.

### The numbers

- **Lines** are different line numbers. A line that the file lists twice counts once.
- **Branches** come from the `(covered/total)` in the file, or else from its list of conditions. When neither can
  be read, the branch numbers are empty and the line numbers stay.
- **Coverage gaps**, the lines and branches that no test reaches, are stored only for matched methods. So a method
  without gaps is fully covered only if its own row is `Mapped` in a usable report. The `get` and the `set` of a property
  have their own gaps. Together they are those of the property, and a line that both miss counts once.

### Who uses them

Choosing methods, the evidence in a prompt and the comparison before and after all ask for three things: the
version name above, a usable report and a `Mapped` row.

A before and after pair must also have the same scope, source project, test project and framework:

| | |
|---|---|
| `Paired` | both sides are there and fit |
| `MissingBaseline`, `MissingPost`, `MissingBoth` | one side or both weren't measured. |
| `ScopeMismatch` | both were measured, but not the same thing |

An attempt's `impact_measurement_status` is `Complete` when coverage and mutation both have a pair, `Partial` when
one of them has, and `Missing` when neither has. In `project-validation.csv`, `HasCoverage` is true only for a usable report with this version name.

## Mutation testing

What is mutated is decided by [what-to-mutate](../reference/rules.md#what-to-mutate) for a baseline, and by
[what-to-mutate-for-a-method](../reference/rules.md#what-to-mutate-for-a-method) for an attempt and the baseline that it is
compared with.

- **The score** is killed and timed out mutants by all that count: those, the survived and the uncovered ones. A mutant that
  doesn't compile or is ignored isn't counted.
- **The score of a repository,** `test_runs.mutation_score`, counts the mutants of all its reports together. With one
  report it is the score of that report.
- **Missing** means that Stryker left no report. The log says when it was the time limit. A repository with several reports
  has a score as soon as one of them is there, and an experiment measures such a baseline again.

**What an attempt newly killed,** `mutants_newly_killed` in `Analysis`, answers which mutants of the target the attempt's
tests notice and the tests before didn't.

- **Unit:** a mutant of the target method. It counts when it survived the baseline and was killed or timed out after the
  attempt. Static ones are left out.
- **Compared with what:** the same mutant in the attempt's own baseline run, known by its
  [place in the method and what it changes](../reference/database.md#mutants). Stryker's number isn't used, since code that an
  agent adds elsewhere changes it. `lines_closed` compares lines by their distance from the method's first one, for the
  same reason.
- **Missing** means that one of the runs didn't measure the method, or that the attempt changed the method itself. It then
  has other lines and other mutants. `method_mutation_score_after` is the one of its new version.
- **Both lanes** mean the same by it. Only an agent can change production code.
- **Which test did it** is in the table `mutant_tests`, for every attempt.

**Which tests kill a mutant** is answered for all of them: Stryker goes on after the first test that fails.

- **A missing killing test** means that the test didn't reach the mutant, or that Stryker saw it reach the mutant and named
  no failure. That is nearly always a test that passed with the mutant. For a mutant that timed out it means nothing,
  because Stryker lists no test for it.
- **About two in a hundred are missing** by accident. That many of the killing tests of one run weren't named in another run
  of the same code (`yellowfeather/dbfdatareader`, Stryker 5.2.0). Stryker had seen nearly all of them reach the mutant, and
  why they weren't named isn't known. Testing several mutants in one run doesn't seem to be the reason. So don't call a test
  redundant because of a single mutant.
- **A line without a mutant** says nothing about its tests: `mutant_tests` can't tell which of them reached it.

### Redundant tests

`testmap redundant-tests --config <the study's config> --output <a new file>` lists the tests that do nothing to the mutants that
the others don't do. It reads the databases of a study, runs nothing, and changes nothing. The rule is
[redundant-test](../reference/rules.md#redundant-test).

| Column | |
|---|---|
| `repository`, `attempt_id` | the repository, and for a generated test its attempt: `id` in the table `attempts`. Empty for a test of the repository |
| `member_id`, `test`, `file` | the test: `id` in the table `members`, its name with its class, and its file |
| `verdict`, `reason` | `needed`, `possibly-redundant` or `not-judged`, and for the last one why |
| `can_go` | whether it is in the set that can go together. Empty for a generated test |
| `replaced_by`, `replaced_by_ids` | tests that together do to the mutants what this one does. When it can go, none of them does |
| `mutants_killed`, `mutants_run` | how many mutants it kills and runs, once for each report |
| `only_it_kills`, `only_it_runs` | how many of those no other test kills or runs |

- **Which run:** for the repository's tests the newest baseline, and for a generated test the run that measured its attempt. That
  one has only the mutants of the target method, or of its file, and so does the answer.
- **It is a question and not an answer.** The mutants can't tell what a test tells its reader, nor that it covers a line
  without a mutant. Take the tests out and run the others before you believe it. The task
  [`reduce-tests`](../CONFIG.md#making-groups-of-tests-smaller) does that with its approach `deletion`, and compares it with models
  and agents that merge the tests.
- **Coverage alone isn't enough to decide it.** In [a study of 18 Java
  projects](https://mir.cs.illinois.edu/gyori/pubs/fse14reduction.pdf), suites made smaller by statement coverage lost up to
  20.5 % of the killed mutants.
- **Many tests without a verdict** usually come from mutants that made the tests run too long. Stryker names no test for them.

## Flaky tests

Which of a repository's own tests passed in one of the three check runs of its image and failed in another. The rule is
[flaky-test](../reference/rules.md#flaky-test).

- **Unit:** a test by its full name. For cases whose names change from run to run, their test method, once for all of them.
- **It belongs to its three runs, not to the image.** Checking the same image again can give another list. An image that is
  used again keeps the first one.
- **Missing isn't zero.** `check_runs` is 0 in an entry of `images.yaml` that is older than this list. A run with a saved image
  has no `flakyTests` in its `image-check.json`, because it didn't check the image.
- **Nothing depends on it yet.** Coverage, mutation and the label of an attempt are the same with and without it.

It is in `images.yaml` and `image-check.json`, not in the database.

## Tokens

Version name: `token-accounting-v2`. The words are in `TokenUsageVocabulary`.

**What the model server says counts, for models and agents alike.** TestMap adds up the tokens that each answer names: of its
own calls as they come back, and of an agent's in the [proxy](../SETUP.md#agents) that passes them on. Input is all that went
in, what the server had cached included. Output is all that came out, what was thought and not shown included.

Two cases are still counted in another way, and `usage_source` names it. Say so wherever you compare them.

- **A model whose server doesn't say,** and the providers Ollama, Google and Amazon for TestMap's own calls: an
  [estimate](#estimates) from the text.
- **An agent that still has an image of its own:** what [the tool reports](#agents-with-an-image-of-their-own).

| Status | Meaning |
|---|---|
| `complete-reported` | the server or the tool reported input and output |
| `complete-estimated` | TestMap counted the text of every call |
| `partial` | only a part is known |
| `missing` | nothing is known |
| `not-applicable` | nothing was sent to a model |

A total is there only when input and output are both known.

- **A repeated call counts again.**
- **A call that fails** has no known output. The step of a model is then `partial` and has no total. For an agent a failed
  call counts as none, since it tries again by itself.
- **When one answer of an agent doesn't say what it took,** the attempt is `missing`, because a sum would be too low.
- **`model-calls.jsonl`** in an agent's folder has one line for each call, with its time, status and tokens, and not what was
  said.

An attempt of a model adds up its steps. A part that one step lacks is empty for the attempt.

**Repairs add up.** `cumulative_tokens` is what a method has cost since its first answer, this repair included. It
starts again with each new first answer. Once a step in the chain has no count, the sum is empty from there on.
Never add up the cumulative values of a chain: the last one is the cost of all of it.

### Estimates

Counted with the `cl100k_base` tokenizer, whichever model answers, so the numbers compare lengths of text and not
bills. In `TestGenerationPipelineService`:

- **Input** is the system prompt and the prompt, or the prompt alone in a mode that sends no system prompt. What
  the provider adds around it isn't counted.
- **Output** is the text that came back, also when it was empty or no use.

### Agents with an image of their own

Read from what the tool leaves behind, in `AgentUsageReader`:

| Tool | From | Input | Output |
|---|---|---|---|
| Gemini CLI | the last result, by model where it says | prompt | total minus prompt, or answer, thoughts and tools |
| OpenHands | the state it saves, summed over its models. A state with only zeros isn't used | prompt, cache included | completion, reasoning included |
| Aider | every "Tokens:" line, summed | as printed, so rounded, such as 12k | the same |
| Copilot CLI | its usage metric, else its calls summed, else the last line it prints | with cache | with reasoning |

For the tools that are summed, a call or a model that reports only one of the two adds nothing to the other. So a
sum can be `complete-reported` and still too low. The size of the prompt that
TestMap sent is stored too, as an aid, and is never the cost.

### In the analysis

`effective_tokens` is the cost to compare. For one attempt it is the agent's total, or the LLM attempt's
cumulative count. For one method it is the sum of the agent's attempts, or the last cumulative count that is
known. When a repair chain has a step without a count, that last known one leaves out what came after it, so read
it as "at least". [The data reference](../../Analysis/docs/data_reference.md) has every column.

## Assertions

A count and a label for how strong a test's checks are. [Assertions](../ASSERTIONS.md) has the rules, under the
version name `strength-1`. When you compare the lanes:

- **An agent's test is always read as part of its project.** A model's test that didn't compile is read as text,
  where mock checks and helpers outside its code are missed. Its label can be too weak, never too strong. Compare
  failed attempts within one `assertion_basis`, or leave them out.
- **An agent often writes several tests in one attempt**, and the label of the attempt is the strongest they earn
  together. Use the rows of single tests to compare how tests are written, and the attempt's row to compare what
  an attempt delivers.
- **There is no before.** A label describes a test, not a change.
- **Fill in the list of a project's own assertions before a study starts**
  ([settings](../CONFIG.md#assertions-a-project-wrote-itself)). It holds for every lane, and without it many labels
  are `Unknown`.

The labels haven't been compared with labels by hand yet. Do that for about 100 tests before a paper uses them.

## Test smells

The library XNoseNext finds them, and `test_smells` has each once for a test or a class.
What it looks at isn't always what the name of a smell says, so here it is:

| Smell | The test has it when |
|---|---|
| `assertion-roulette` | The test has more than two statements that start with `Assert`. |
| `bool-in-assert-equal` | `Assert.Equal` has `true` or `false` as one of its first two arguments. |
| `conditional-test` | The test has an `if`, an `else`, a `switch` statement or a loop. |
| `constructor-initialization` | There is a class with a constructor inside the test. |
| `cyclomatic-complexity` | The test has ten or more of `if`, `else`, `switch` statements and loops together. |
| `duplicate-assertion` | The test has the same call, such as `list.Add`, more than once, whatever the arguments. Assertions don't count. |
| `eager-test` | The test calls two or more different methods of the same variable or class. `Assert`, `Console` and `Thread` don't count. |
| `empty-test` | The test has no statement. |
| `equal-in-assert` | The argument of `Assert.True` or `Assert.False` has an equals sign in it, such as in `==`. |
| `expected-exception` | The test has the attribute `ExpectedException`. |
| `ignored-test` | The test is skipped. |
| `magic-number` | A call with two arguments or more has a whole number as exactly one of the first two, such as `Assert.Equal(3, count)`. |
| `obscure-inline-setup` | The test declares more than ten local variables. |
| `redundant-assertion` | A call has the same text as its first and its second argument. |
| `redundant-print` | The test writes to the console. |
| `sensitive-equality` | An assertion has `ToString` in its arguments. |
| `sleepy-test` | The test calls `Thread.Sleep`. |
| `unknown-test` | The test has no statement that starts with `Assert`, and no call that looks like an assertion of another library. |

`lack-of-cohesion` is the only one of a whole class: its tests have little in common.

A smell is a hint and no fault. Nobody should report a number of them without looking at some by hand.

To count them in a repository, for example before a study chooses which ones to [have removed](../CONFIG.md#removing-a-test-smell):

```sql
SELECT smell_id, COUNT(DISTINCT member_id) AS tests
FROM test_smells JOIN members ON members.id = test_smells.member_id
WHERE members.origin_kind = 'Baseline'
GROUP BY smell_id ORDER BY tests DESC;
```

`testmap export tables` writes the same two tables for many repositories together.

Decided in `TestSmellService`, with the texts in `TestSmellKinds`.

## Finding tests

Which methods are tests, of which framework, and which projects hold them, decides which methods an experiment can
choose and what counts as a test everywhere else. The compiler and MSBuild answer that, not a list of names
([rules](../reference/rules.md#finding-tests)).

- **The framework belongs to one test,** in `members.test_framework`. The one in `objects` is what most tests of the
  class have.
- **Empty means unknown,** never NUnit. `members.test_detection_reason` says why. A prompt then names no framework, and
  the existing tests in it show the way.
- **`test_detection` is `name`** when the packages of the project didn't load. Such a test is less certain, since a name
  can belong to anything.
- **How well it worked** is in `environment_records` under `found-tests`: how many of the test methods that ran were found,
  and how many were found and gave no result. `test_detection_differences` lists them.

Models and agents get their methods from the same list, so it means the same for both.

Decided in `TestRules`, `ProjectRules` and `FoundTestRules`.

## Links from tests to methods

Version name: `roslyn-source-test-trace-v2`, in `source_test_mappings.resolver_version`.

A link says that a test calls a method of production code. It decides which methods an experiment can choose, and
[which test a prompt shows](../reference/rules.md#example-test). TestMap reads the code of each test, follows calls into
code of the tests, and stops at the first method of production code. What that one calls is no link of the test.

| `link_kind` | How the test calls the method |
|---|---|
| `Direct` | itself |
| `Helper` | through code of the tests: a helper method, a constructor, a setup method or a fixture |
| `Possible` | through an interface or a virtual method, and the code doesn't say which of several classes the object has |

A pair of a test and a method has one link, the best one.

**Which method a call reaches.** A call through an interface or a virtual method depends on the object. TestMap
follows the object through the code: how it was created, variables, private fields, arguments, factory methods and what
stands for `T`. One class left makes a sure link, several make possible ones. The order of statements doesn't count, so a
variable that is set twice can be either.

- The methods that .NET itself declares, such as `Equals`, `ToString` or `Dispose`, give a link only when the type of the
  object is known. Almost every object has them.
- A mock runs no code of the project, so a call on it is no link, and neither is a call in its setup.
- A method that is passed on, `new()` without a name, and a call to `base` count like any other call.
- What a static field starts with runs once for all tests, so it counts only for a test that reads the field.
- What runs after a test, such as `TearDown`, and what `Dispose` of the test's class does, is left out.

**What isn't seen:** an object from a container for dependency injection or from reflection has only its declared type. So
its call gives a sure link where one class implements the interface, and possible ones otherwise. A request that a mediator
or a web server hands to its handler gives no link to the handler. Calls that the code doesn't write out give none either:
operators, conversions, `Dispose` at the end of a `using`, and taking an object apart into variables. The same goes for
reading a property, and for what a property of the tests does when it is read.

**Compared with Stryker.** After the mutation testing of the whole repository, each link is compared with the tests that
Stryker lists for the method's mutants.

| `stryker_agrees` | Meaning |
|---|---|
| true | the test ran at least one of them. `mutants_reached` says which part, from 0 to 1 |
| false | the report has the test, and it ran none of them |
| empty | the report doesn't say |

It doesn't say when the method has no tested mutant, when Stryker didn't list the tests, when it doesn't say where the test
is, or when the test ran no mutant of the report at all. Mutants that Stryker calls static are left out: any test can have
run them. The comparison never removes a link. It says how good the links are, and decides between examples that
are equal otherwise. Targeted runs in the middle of an experiment don't change it, so a resumed experiment finds the same
examples.

False doesn't always mean that the test never ran the method. Code that runs once for several tests is credited to one of
them, and mutants that Stryker ignored don't count.

A model and an agent get their methods and examples from the same links. Only the repository's own tests count for them.

Decided in `RoslynSourceTestTraceService`, `CallTargets`, `ObjectKnowledge` and `TestLinkCheckService`.

## Versions that don't mix

| Results from | With these | |
|---|---|---|
| version 3 | version 4 | no. Read version 3's results with version 3's `Analysis`. Version 4 stops at a result file with another schema than its own, 5.5 |
| one `prompt_version` | another | no, for what models or agents did with the prompt. In `generation-pipeline-v6`, the prompt of a repair says what the attempt before it ended in. Before, it asked for a fix of compile errors whenever the test was in the file, also when that test had been built, or had passed without a gain. `generation-pipeline-v5` and later versions follow `EnableSpeculativePlanning: false` in an experiment and ask for the test in one step. The versions before ran as if it were `true`, whatever the config says. Agents never use this setting. `generation-pipeline-v4` and `agent-tool-task-card-v3` name the tests that ran a mutant, where the versions before had ids that Stryker made up. From `generation-pipeline-v3` and `agent-tool-task-card-v2` on, prompts give the constructors of the types involved, and no labels or hints |
| before `coverage-integrity-v1` | later coverage | no. Collect again. Old rows aren't filled in, since the files they came from can't show what went wrong |
| before `token-accounting-v1` | later token counts | no. The counts covered other parts |
| `token-accounting-v1` | `token-accounting-v2` | no, for a model. It was estimated then, and is what the server says now |
| one `strength-` version | another | no |
| one version of a group in `rules_version` | another | no, for what that group decides |
| `tests-4` | `tests-3` | yes, unless a project with several target frameworks has tests only in some of them. MSBuild and the compiler are now asked about the newest one, and before about the first |
| `tests-3` | `tests-2` | no, for a repository with NUnit, when you count results by test method or ask which methods can be chosen. The results of a test with cases, such as `[TestCase(1)]`, had no `method_id`, so the methods that only such tests cover were left out. The outcomes themselves are the same. Other frameworks aren't affected |
| `tests-2` | `tests-1` | yes, for which methods are tests. No for `found-tests`: inner test classes with one name in different outer classes counted as one |
| any version 4 database without `mutation_testing_reports.ran_all_tests` | one with it | not opened. Stryker stopped at the first failing test, so `mutant_tests` had less than half of the tests that kill a mutant, and other ones in each run |
| any version 4 database without `attempt_checks` | one with it | not opened. The result files have `task_checks`, which is empty for `add-tests`. All other columns are the same |
| any version 4 database with `experiment_runs.objective` | one with `experiment_runs.task` | not opened. The result files have `task`, `subject_kind`, `subject_name` and `task_succeeded`, and no `objective`. The labels and numbers of `add-tests` are those of `TestSuiteExpansion` |
| any version 4 database with `candidate_cohorts` | one without it | not opened. A later experiment replaced the reasons of an earlier one. The result files have `candidate_list` and `candidate_list_sha256` instead of the ids of a cohort |
| any version 4 database with `attempts` | one without it | not opened. The result files have the same values, but `generation_attempt_id` and `tool_attempt_id` count together now. `mapping_id` in `tool_generated_test_links.csv` is the link to the method that the attempt was about, and empty without one. Before, it could be a link to another method |
| any version 4 database with `mutant_results` | one without it | not opened. `mutants_newly_killed` compared Stryker's numbers and `lines_closed` the lines of the file. Both are the same as before for an attempt that changed only tests. After a change of production code they could count other mutants and lines |
| any version 4 database with `objects.origin_kind` | one without it | not opened. An attempt changed the text and the metrics of the repository's classes, added every call that it moved once more, and could leave a smell on the repository's tests. The metrics and smells of a generated test could be those of another attempt's test with the same name. After the first rollback, the code of an attempt was read without its packages, so its links and the check before the build could miss types |
| any version 4 database with `objects.signature` | one without it | not opened. Types that shared a name in one file had one row, with the text, metrics and coverage of either |
| `roslyn-source-test-trace-v2` | links of an earlier version | no. A call through an interface was linked to every class that implements it, and counted as a direct one |
| `selection-7` | `selection-6` | yes, for which methods an experiment chooses, unless `CandidateGaps.UntestedMethods` is set. In `candidate_inventory`, a method that no test reaches counts in the group `Untested` now, and before in `Coverage`. `generate-tests` puts the first test of a method into a file of its own when it needs one. Before, such an attempt ended as `TestFileMissing` |
| `selection-6` | `selection-5` | no, for which methods are chosen, unless `CandidateGaps.Kinds` is `coverage`. Before, a method could only be chosen for its line coverage, so one with every line covered was never looked at. A database of before isn't opened. The result files have `coverage_gap`, `mutation_gap` and `gap_group` now, and every experiment has a `candidate_list` |
| `outcome-5` | `outcome-4` | no, for chains of repairs: in an experiment they see no coverage and no mutation score, and end with the first attempt that passes. No, for the failure kinds of agents, which had none. The labels of a model's first attempt are the same |
| `outcome-4` | `outcome-3` | yes, when neither the repository's tests nor an attempt's have a skipped one. Otherwise no, for the labels of attempts: before, one skipped test in the project made every attempt of a model fail, and an agent's own test counted as passed when it was skipped |
| `outcome-3` | `outcome-2` | yes for experiments. `generate-tests` now also keeps a test that improves only the mutation score |
| `selection-5` | `selection-4` | yes for the first experiment on a database, and for all without `metric-driven-improvement`. With it, runs of earlier experiments and tests of agents counted in the scores, so a later experiment could choose other methods than on a fresh database |
| `selection-4` | `selection-3` | yes, except for a property. The lines without coverage of its `get` and its `set` both count now, and before only those of the one that the report named last. So its place among the chosen methods and the lines that a prompt names can differ |
| `selection-3` | `selection-2` | no, for which methods are chosen and which example a prompt shows. A config of an earlier version that still has `ContextMappingMode` works. The setting is ignored |
| `tests-1` | results without a `tests-` version | no, for which methods are tests, their framework, and which methods can be chosen. Before it, tests were found by a list of names in the configuration |
| `collect-tests` from `environment-3` on | `collect-tests` before it | no, for tests, coverage and mutation. They run on another .NET version, without a network and in another image. The `image` answer in `environment_records` says which |
| `experiment` from `environment-4` on | `experiment` before it | no, for the same reason. A resumed experiment stops instead of mixing them |
| `environment-10` | `environment-9` | yes. Only what is used again changed: an experiment starts from a copy of a complete collection, and a new one is made when something of the [rule](../reference/rules.md#collection) is another one |
| any run with an `analysis-` version | runs before it | yes. `analysis-1` names the code analysis as it was then. When a number is raised, its row here says what changed |
| `environment-9` | `environment-8` | yes, except for the branches in the coverage of a repository with several test projects and Microsoft's coverage tool. Their number depended on which project ended first, so it could change between two runs of one commit. Covered lines are the same, and so is the coverage of the runs for one method, which have one test project |
| `environment-8` | `environment-7` | yes, when each project has one target framework, written in its own file. No for the others. The code was read for the first framework that a project lists, and the runs for one method used it too, while the repository's own tests ran as the newest. Now all of them use [one](../reference/rules.md#project-framework), and so does the mutation testing of the repository, for which Stryker chose by itself. A framework from `Directory.Build.props`, or one that a project lists only on Windows, was read wrongly. Collect such a repository again |
| any run from `environment-7` on | runs before it | yes, for the mutation score. No, for which tests kill a mutant. An experiment that was started before stops instead of mixing them |
| any run from `environment-6` on | runs before it | no, for a repository with several solutions, with test projects whose coverage tools differ, or whose tests ran twice. The answers `what-to-test`, `coverage-tool` and `what-to-mutate` in `environment_records` say what was chosen |
