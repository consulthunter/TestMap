# Decisions

Status: reference · last checked 2026-12-27 at 4196f2a · left: nothing

Why things are the way they are, so that nobody has to work it out again or undo it by accident. What the rules
say is on the pages for users; here is only the reason, and what was turned down. When a decision changes, change
its entry and say what replaced it.

## Targets

How they work: [targets](../components/targets.md).

**An exact commit, never a branch.** A branch moves, and then two models no longer work on the same code. The
commit is checked out by itself, without a branch, and looked up again after the checkout.
*Turned down:* short commits and tags, which can come to mean something else.

**The full history is fetched.** A shortened copy is faster, but an old commit may be missing from it.

**One folder, one database and one set of artifacts for each commit.** The tables describe a repository and don't
say at which commit. Keeping commits apart by folder needs no change to them, and nothing can mix.
*Turned down:* the commit as a key in every table, a much larger change with the same result.

**A target that can't be fetched stays in the list, with its reason.** It was drawn into the sample, so leaving it
out silently would change the sample.

**Two fingerprints.** One says which list the targets came from, the other which target file a run used.

**`check-projects` reads the list of files at the commit.** GitHub's usual pages show the default branch, which has
moved on. Going from the commit to its list of files gives the right one, without cloning.

**A list of files that was cut short can prove tests, never their absence.** GitHub cuts very large lists. What is
in the part it sent is there; what isn't may be in the rest.

**The rule for "has tests" looks only at paths.** It is a cheap first look, and the build finds out the rest. `test`
has to be a word of its own, so `contest` isn't one.
*Turned down:* reading project files for test packages, which needs a request for every file, and folder names alone,
which miss repositories that have only `Foo.Tests.csproj`.

**Exit code 2 for "finished, but not everything is settled".** A script has to see the difference between a list
that is complete, one with gaps, and a command that failed.

**Files that never change, and one that points to them.** Several files can't be replaced in one step. So those with
the content carry their fingerprint in the name, and the one that points to them is written last.

**A renamed repository is refused.** Following it would study another repository than the one that was drawn.

**The default branch is read, then its newest commit, then the default branch again.** If it changed in between, the
commit may belong to neither, so the whole reading is done once more, and then it stops.

**No waiting for GitHub's limits.** It can take up to an hour, and a command that seems to hang helps nobody. The
file says when to try again.

**Whether there was a token is recorded, the token never.** It explains limits and private repositories.

## The working copy

**One service makes every check, for both lanes.** Checks spread over the code would drift apart, and then the
lanes would no longer be held to the same thing.

**Undoing an attempt goes back to the target's commit, not to where the repository stands.** An agent may have
committed.

**Changes that TestMap didn't make are never deleted.** It refuses the folder instead. What a killed attempt left
behind is marked as TestMap's own, and that is cleaned up.

**Line ends are fixed to what the commit has.** Otherwise Windows changes them on checkout, and a container on Linux
sees every file as edited.

## The image of a repository

How it works: [setup](../SETUP.md#an-image-for-each-repository).

**The Dockerfile is written from checked values.** A repository and its workflow files are other people's text. A
value with any other character than the allowed ones ends the build, and commands with such a value never go through a
shell.
*Turned down:* escaping. One mistake in it would run a stranger's command.

**The source comes from git's objects, not from the checkout.** So a file that was never committed can't get in.

**No fallback to the shared image.** Two repositories would then have been measured in two ways, and only the log
would say so.

**Test methods are compared when the names differ.** Some names change by themselves, such as with a random argument,
and one of them would cost the whole repository. A method that is missing or new in one run still does. A method that
finds fewer cases doesn't, so the numbers are listed and TestMap warns.
*Turned down:* comparing only full names, and comparing only methods from the start, which would hide the difference.

**The first check run is the baseline.** A fourth run would measure the same thing again.

**The fingerprint is of the whole recipe text.** Nobody has to remember to raise a number when the recipe changes. The
versions of the tools are compared too, by a label on the shared image. Its id wouldn't do, since every build gives it a
new one.
*Turned down:* a warning and going on with the old image, which would mix two kinds of results.

**The list of saved images is a file, and Docker has the last word.** An entry counts only when Docker has exactly that
image. One without an entry is checked again, not trusted.
*Turned down:* the database, because there is one for each repository and commit.

**Flaky means different outcomes in the check runs, and nothing else.** Those runs happen anyway, in the same image, so
the list costs nothing and anyone can check it.
*Turned down:* a score from signs in the code, which version 3 had and nothing used.

**A name decides what TestMap may remove, not a label.** An image built on a repository's image inherits its labels. So
prune needs both labels, a name that only TestMap gives, and the id that it showed.

**Tools that nobody knows aren't the same tools.** The label with their versions goes from the shared image to each
repository's image, so it is still there when the list is lost. Without it, the run stops.

**The size limit counts what Docker has.** Each folder with targets has a list of its own, but they share the disk. An
image gets its real name only when there is room for it, so the limit can only ever remove an image that the same run made.

**An import loads a clean copy, never the file itself.** `docker load` takes every name it finds, in several places, and
one could replace the shared image. So TestMap checks each part by its checksum and writes the files with the names itself.
*Turned down:* looking for known tricks in the file, which misses the next one.

**Every run of an attempt gets a new container, with the changes copied in.** So nothing of one attempt, not even its
compiled output, can reach the next.
*Turned down:* one container for the whole experiment, which is faster and has to be cleaned up right every time.
*Also turned down:* the checkout as a folder of the container, which is what the shared image does.

**An attempt gets a network only while new packages are restored.** An agent may add a package, and without a network
its attempt would always fail to build. Its tests still run without one, like the baseline that they are compared with.

**Earlier results are used only when every part that can change them is the same.** The parts are in the rule
[collection](../reference/rules.md#collection). The build of TestMap is one of them, since a fixed bug in reading a report
changes numbers that no version name shows.
*Turned down:* trusting the commit alone, and asking for the rules' versions alone.

**An experiment with attempts from another image stops.** It could also measure everything again, but that would pay for
the models twice without asking, and leave both kinds of rows in one result file.

**Results are unpacked file by file, without links.** The code in the container isn't trusted, and a link could point
at a file of the host.

## Logs

**One folder for each run, named by date, time and repository, in UTC.** The folders sort by time, and a run that
crosses midnight stays in one place. Two runs in the same second get a number, which is reserved with a file,
because creating a folder that already exists isn't an error.

## Coverage

What the rules are: [measurements](../components/measurements.md#coverage).

**Rows are saved before they are matched.** They used to be saved only when a match was found, so everything else
disappeared, and a repository without coverage looked like one where matching had failed.

**Every try is written down, in a file.** Reading that out of log messages breaks when a message is reworded. Since the
plan came, TestMap writes the file itself, because it decides which tool is tried.

**That file is kept as it is, on the report.** Two more tables would have held the same for a few questions
a year.

**When a collector gives no file, the next one is tried.** Repositories differ in which one works. It costs
another run of the tests, so the second one runs only when it is needed, and only for the test projects that need it.

**TestMap chooses the first tool from the CI and the packages.** Before, every repository started with the same one, and
the first file that came out ended the search. A test project whose tool differs from its neighbor's then had no coverage.

**Only files of this run, by hash and not by name.** Test projects like to give their files the same name, and an old
file looks like a new one.

**Counts, not only rates.** A rate can't be turned back into a number of lines. Each count says whether it could
be read, so zero lines covered and no answer stay apart.

**No guess between two matches.** A line counted for the wrong method is worse than one that is missing.

**Old rows weren't filled in.** What was dropped is gone, so the repositories have to be collected again. A new
label on old rows would only hide that.

## Agents

How it works: [agents](../SETUP.md#agents).

**An agent runs in the repository's own image, as root, like the tests.** In another environment or as another user it could
fail or pass for reasons that its tests don't have.

**The agents are in one image that is lent to the container.** One image for each pair of agent and repository would be many, and
each repository's would be new after every new version of an agent.

**The container reaches the model through a second container.** On a network without a way out, Linux can still reach the host and
Docker Desktop can't. A container on two networks works on both.

**An agent doesn't get what came after the commit,** because the change that it is asked for can be in there. It gets what came
before, as a developer would.

## Tokens

What the rules are: [measurements](../components/measurements.md#tokens).

**What the server reports counts, for models and agents alike.** Until `token-accounting-v2` the attempts of a model were always
estimated, because providers report usage in different ways or not at all. But an agent's calls can't be estimated, so the two
were never comparable. Now one reader takes the numbers from the answers of both. An estimate is only left where the
server says nothing, and is marked.

**What the provider adds isn't guessed.** It differs by model and isn't visible.

**Repeated calls count.** They cost something, and leaving them out makes an unreliable model look cheap.

**A call that failed has unknown output, not zero.**

**Totals are worked out, not stored beside their parts** where the parts are there, so that the two can't
contradict each other.

**The cumulative cost of repairs is worked out in the order of the attempts.** Stored on every attempt, it would be
wrong as soon as one is measured again.

## Assertions

What the rules are: [assertions](../ASSERTIONS.md).

**A count and a label took the place of tracing each assertion to the method under test.** The tracing was
experimental, and the mutation score answers its question better: does the test notice when the method is wrong?

**An assertion that isn't known is `unknown`.** A guess would look like a measurement.

**An attempt gets the label of all its tests together.** An agent chooses how many tests to write, so the attempt is
what can be compared.

## Studies

**Both lanes share the methods, the commit, the baseline and the definition of success.** What only one lane has,
such as an agent's log, is looked at apart.

**A passing test and a useful test are two outcomes.** A test that passes and changes nothing is a success of the
first kind only.

**Averages over attempts, methods and repositories are kept apart.** Repositories differ in size, so each answers
another question.

**A changed meaning gets a new version name.** That is what makes it safe to change a rule at all: old and new rows
can be told apart, and nobody has to remember when it happened.
