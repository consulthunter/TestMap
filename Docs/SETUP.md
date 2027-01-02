# Setup

This guide gets TestMap from a fresh checkout to a small local experiment.

## Dependencies

Install:

- .NET SDK 10. It is enough for repositories that target older versions too: it loads their projects for
  analysis, and their tests run in the validation image, which has the SDKs 6 to 10.
- Git
- Docker Desktop
- A Docker context that can run Linux containers, usually `desktop-linux`
- API credentials for any LLM providers or tools you plan to run

Optional but useful:

- Stryker.NET or project-specific mutation tooling when collecting mutation data
- A local OpenAI-compatible endpoint if you use `custom-openai`

## First-Time Setup

From the repository root:

```powershell
dotnet run --project .\TestMap\TestMap.csproj -- setup
```

This creates or refreshes:

- `TestMap/Config/default-config.json`
- `TestMap/Data/example_project.txt`
- `TestMap/.env`
- Docker image names in the generated config

The setup command does not fill in secrets. Add secrets to `TestMap/.env` or to your process
environment.

## Secrets

`Program` loads `.env` from the working directory and from the config file's parent directories. With
the default layout, `TestMap/.env` is loaded when you pass a config under `TestMap/Config`.

Supported `.env` style:

```text
OPENAI_API_KEY=...
CUSTOM_API_KEY=...
ANTHROPIC_API_KEY=...
GEMINI_API_KEY=...
GOOGLE_API_KEY=...
GITHUB_COPILOT_TOKEN=...
GITHUB_TOKEN=...
```

`GITHUB_TOKEN` is a GitHub personal access token (PAT) used by `targets create --url` to resolve the
current default-branch head and by `check-projects` to inspect the exact commit declared by each
pinned target. Public repositories may be available anonymously within API limits; private targets
require a classic PAT with `repo` or a fine-grained token with Contents: read. Artifacts record only
whether access was authenticated or anonymous. Missing, expired, insufficiently scoped, or
rate-limited credentials produce explicit failure or indeterminate observations, never a no-tests
classification.

Avoid shell syntax in `.env`:

```text
export OPENAI_API_KEY=...
```

The parser expects `NAME=value` lines. Double quotes are trimmed; single quotes are not.

## Target Repositories

For measured workflows, `RuntimeConfig.FilePaths.TargetFilePath` points to a pinned YAML target
manifest. Create a one-repository schema-3 manifest directly from GitHub:

```powershell
dotnet run --project TestMap -- targets create `
  --url https://github.com/consulthunter/TestMap-Example `
  --output TestMap/Data/testmap-example-targets.yaml
```

CSV import remains available for a repository set. Plain URL lists are accepted only by discovery
workflows because they do not pin an immutable revision.

TestMap clones or refreshes repositories under `RuntimeConfig.FilePaths.TempDirPath` and writes each
project database under the configured output directory.

## Log Storage

`RuntimeConfig.FilePaths.LogsDirPath` selects the log root. For a legacy URL-list run, TestMap writes
project logs beneath a readable UTC hierarchy:

```text
Logs/2026-07-16/14-05-09_owner-repository/<project-id>.log
```

The date parent is always `YYYY-MM-DD` and the project directory starts with `HH-mm-ss`. Same-second
collisions add deterministic `-02`, `-03`, and later suffixes. The project ID remains in the log
filename and persisted run identity for legacy runs; it is no longer the directory prefix. Pinned
manifest runs use `run.log` in the same readable directory. Their workspace, database, and artifacts
remain commit-scoped, and their exact revision remains in provenance records.

## Docker Images

The default config expects local Docker images such as:

```text
testmap4/validation-sdk-all:latest
testmap4/agents:latest
testmap4/dotnet-agent-base:0.1
testmap4/agent-openhands:latest
testmap4/agent-aider:latest
testmap4/agent-copilot:latest
```

The exact images needed depend on the commands and tool lanes you run. Validation uses the validation
image. Agent-tool experiments use the images listed under `RuntimeConfig.Docker.Images.AgentTools`; their Dockerfiles
live under `TestMap/Docker/agentic-tools/`. `testmap4/agents` has Claude Code, Codex and mini-swe-agent, for
[a container of the repository's own image](#agents). Each of the others has an image of its own, on top of
`testmap4/dotnet-agent-base`.

Before a long run, check `docker images` sizes. A broken build can leave an image tagged to an
empty `FROM scratch` image of a few hundred bytes, which fails only when an attempt starts.

### Beside version 3

Version 4 has names of its own, so `setup` and its runs leave the images and containers of version 3
alone:

- Images are named `testmap4/...`.
- A test container is named `testmap4-<repository>-<run id>`, an agent container
  `testmap4-<tool>-<attempt>-<random>`.
- Every image and container has the label `testmap.version=4`. A run removes only containers with that
  label that an earlier run left on the same workspace.

A config copied from version 3 still names its images: change them to `testmap4/...`, and the paths too.
Use a second clone, never the checkout that is running an experiment.

A database from version 3, or from a build of version 4 before its layout was settled, isn't converted. Version 4
stops with a message when a config's output folder holds one, and leaves the file as it is
([database](reference/database.md#versions)). The same goes for a results file, which has other columns now. Give version 4
an output folder and an `ExperimentConfig.OutputPath` of its own. Analyze results of version 3 with the
`Analysis` folder of version 3.

To see everything version 4 has, or to remove its containers:

```powershell
docker images --filter label=testmap.version=4
docker ps --all --filter label=testmap.version=4
docker rm --force $(docker ps --all --quiet --filter label=testmap.version=4)
```

One thing is shared: Docker Desktop reaches either Linux or Windows containers. `setup` doesn't switch it
while Linux containers are running, and skips the Windows image instead. A run does switch it for a
repository that needs Windows, so don't start one while version 3 is running.

### An image for each repository

`collect-tests` builds an image for each repository and commit, except on Windows. The image has the .NET versions the
repository asks for, its packages, its source and the compiled output. TestMap then runs the tests three times
without a network, and keeps the image only if every run finds the same tests. When only the names of some cases
change, such as with a random argument, the same test methods are enough, and TestMap warns. The rules are under
[image](reference/rules.md#image), [image-dotnet](reference/rules.md#image-dotnet) and
[image-check](reference/rules.md#image-check).

- **It needs the shared validation image.** Stryker and the tools that merge coverage are copied from it, so run
  `setup` first.
- **The tools are layers on top.** The image itself has none of them. A layer with the coverage tools and one with Stryker
  are built on it when they are needed, which takes a few seconds. Their names end in `-coverage` and `-mutation`. A new
  version of a tool replaces only its layer.
- **What runs in it** is a plan that TestMap writes for each run: which solutions and projects are tested, with which
  coverage tool, what is mutated, and a time limit for each command. The rules are [what-to-test](reference/rules.md#what-to-test),
  [coverage-tool](reference/rules.md#coverage-tool), [what-to-mutate](reference/rules.md#what-to-mutate) and
  [time-limit](reference/rules.md#time-limit). The plan goes into the container together with a short script that runs one
  step of it, so another plan builds no image.
- **Name:** `testmap4/repo/<owner>/<repository>:<commit>-<fingerprint>`. The fingerprint stands for the recipe: the
  exact .NET image, the .NET versions, what is built and the build configuration. While an image is being checked, its
  name ends in `-unchecked`.
- **Building uses the network** to install .NET and restore packages. The containers that run the tests have none, and
  see no folder of your machine.
- **What stays out:** everything that isn't in the commit, such as a `.env` file, and TestMap's own results. `.git`
  goes in only when a project uses `Nerdbank.GitVersioning`, `GitVersion` or `MinVer`, which read the history. Its
  config, which can hold a password, never does.
- **Never push such an image.** It holds other people's code and packages.
- **What happened** is in the output folder of the repository, under `image/<run>/`: the Dockerfile,
  `image-check.json` with the result and the reason, and the test results of each run. `comparedBy` says whether the
  full names matched (`names`) or only the `methods`. `changedMethods` then lists how many cases each run found.
- **Every step that ran** is under `steps/<run>/`, also for a run in the shared image: the plan as `plan.json`, and for
  each step the commands with their exit code, their time, and the result files they left. A step that ran again has a
  number at its end.

When an image can't be made, the repository fails with a category that names the phase:

| Category | |
|---|---|
| `image_recipe` | a value, such as the path of a solution, has characters that TestMap doesn't put into a Dockerfile |
| `image_source` | the source of the commit can't be read |
| `image_sdk` | .NET can't be installed |
| `image_restore` | the packages can't be restored |
| `image_build` | the repository doesn't build |
| `image_tools` | the shared validation image is missing, doesn't say which tools are in it (run `setup` again), or a layer with its tools can't be built |
| `image_check` | the tests ran, but found nothing or not the same test methods each time |
| `image_changed` | an image of this commit is saved, but the recipe is another one now |

### Saved images

An image is used again: the next `collect-tests` on the same commit builds nothing, and runs the tests once for its
baseline. [Experiments](#experiments-from-a-saved-image) use it too, and start from [what was collected in
it](#saved-databases). What is known about each image is in **`images.yaml`, beside the target file**, with its id, size, date and
number of tests. The file is about this machine, so git ignores it. When an image isn't in it, the next run checks that
image again and adds it. When an entry is broken, the run stops and names it.

```powershell
dotnet run --project .\TestMap\TestMap.csproj -- images list --config <config>
dotnet run --project .\TestMap\TestMap.csproj -- images prune --config <config>          # shows what would go
dotnet run --project .\TestMap\TestMap.csproj -- images prune --yes --config <config>
```

- **Flaky tests** are listed with the image: the tests that passed in one of the three check runs and failed in another.
  `images list` has their number, `images.yaml` their names, and `image-check.json` the outcome of each run. A `-` in
  `images list` means that nobody looked, because the entry is older than this list. The rule is
  [flaky-test](reference/rules.md#flaky-test).
- **`images prune`** without a choice takes what nothing uses any more: older images of a commit that has a newer one,
  and unchecked ones that are older than a day. `--repository <owner>/<name>` takes every image of one repository, and
  `--all` takes those of every one. It removes nothing without `--yes`, and it covers the images of every target file.
  The [databases](#saved-databases) of an image go with it.
- **What prune shows but leaves alone:** an image from before names had a fingerprint, unless you choose it with
  `--repository` or `--all`. Also any image whose name isn't one of TestMap's: Docker gives whatever is built on a
  repository's image the same labels, so only the name tells. That includes an image that lost its name to a rebuilt
  one. Remove it yourself with `docker image rm <id>`.
- **The layers with the tools** aren't listed by themselves. They go with the image that they are on.
- **When the recipe changes,** its repository fails with `image_changed`, because results from two images don't belong in one study. Set
  [`Docker.RepositoryImages.RebuildChanged`](CONFIG.md#runtimeconfig) to build a new one.
- **Size limit:** when the saved images reach `Docker.RepositoryImages.SizeLimitGb`, a new image is still built, checked
  and used, and then removed. It keeps its `-unchecked` name meanwhile. The log says so, and `image-check.json` has
  `"saved": false`. An image that was there before is never removed for the limit. What is collected in an image that
  isn't saved isn't kept for other experiments either.
- **`docker system prune -a` would remove them all.** Docker's build cache is separate and also grows:
  `docker builder prune` empties it for every project on the machine, and Docker Desktop's disk file on
  Windows doesn't shrink by itself.
- **For another machine or an archive:** `images export --repository <owner>/<name> --output <file>.tar` writes the image,
  and its entry as `<file>.tar.yaml`. The layers with the tools stay out, so the other machine needs the shared image for
  them. When one commit has several images, `--fingerprint` chooses one.
  `images import --input <file>.tar` loads it there. It checks every part of the file and refuses one that holds
  anything but that image, then gives Docker a clean copy, so it needs the size of the file once more in the temporary
  folder. The databases that were collected in it come along in a third file, `<file>.tar.databases.tar.gz`. Keep the three
  together. Without that one, the image is loaded and the next experiment collects again. It never replaces an image. The files hold other people's code and packages, so don't publish it. And import
  only files you trust: the check says that the image is the one in the entry, not that its content is harmless.

### Saved databases

**A repository is collected once, and every study starts from a copy.** When `collect-tests` or the first `experiment` has
collected a repository completely, TestMap saves a copy of `analysis.db`, with Stryker's reports. Nothing writes to it any
more. The next `experiment` on that commit, also one with another `OutputDirPath`, copies it into its output folder and goes
on from there. It analyzes no code, builds nothing, runs no test for the baseline and no mutant. What its attempts add is
only in its own copy.

- **Where:** in the folder `databases` beside `images.yaml`. Set
  [`FilePaths.DatabasesDirPath`](CONFIG.md#runtimeconfig) for another place. `images.yaml` names each one under the image that
  it was collected in, with its checksum.
- **When a repository is collected again:** when the commit, the image, Stryker or a coverage tool, an answer about the
  environment, a setting that can change the result, the rules, the code analysis or the layout of the database isn't the
  same any more. The log says which one, and what it was then and is now. The new collection gets a database of its own, and
  the earlier one stays. The whole list is in the rule [collection](reference/rules.md#collection).
- **To collect again although nothing changed,** run `collect-tests`. It never uses a saved database, and the next
  experiment gets the newest one that fits.
- **What isn't kept:** a collection that was interrupted, failed, or lacks coverage or a mutation report. One whose code
  wasn't read completely, because a project couldn't be analyzed or a package feed didn't answer. One in the shared image
  or on Windows. And whatever `generate-tests` made.
- **An output folder keeps what its experiments started from.** `collect-tests` replaces the database in it, unless that holds generated
  tests, to which it adds. When it holds an experiment, `collect-tests` stops, and so does an `experiment` for which
  something of the above has changed. Choose another `OutputDirPath` then. Nothing in the folder is changed.
- **Size:** `images list` shows each database under its image, with its size, and whether an experiment would use it. They
  don't count for `SizeLimitGb`, and TestMap never removes one by itself. `images prune` shows the ones that nothing can use
  any more and those with a newer one for the same, and removes them with `--yes`.

### Experiments from a saved image

On Linux, `experiment` uses the repository's own image too, and builds it when there is none.

- **Every attempt runs in a new container of it.** Only the files that the attempt changed go in. There is no network,
  except while the packages are restored after an agent changed a project file. The rule is
  [attempt-container](reference/rules.md#attempt-container).
- **What is already collected is used again,** so an experiment, also a restarted one, builds nothing and repeats no
  mutation testing ([saved databases](#saved-databases)).
- **An experiment that goes on needs the image that it started with.** With another image, other tools, another
  `StrykerConcurrency`, another share of the machine or other rules it stops before the first attempt and names the difference, because the attempts that
  are done don't compare with the rest. So don't remove an image while an experiment on it is unfinished: one that is built
  again usually has another id. To start from the beginning, choose another `OutputDirPath`.
- **When the size limit is reached,** the image lasts for one start of the experiment and is then removed. Such an
  experiment is measured again from the baseline at every start, and can only go on when the new image has the same id. Make
  room or raise the limit before a long one.
- **A repository without an image has no experiment.** `project-validation.csv` has the reason.

### Agents

Claude Code, Codex and mini-swe-agent run in a container of the repository's own image, so they build and test in what their
tests are judged in. `setup` builds one image with all three, `testmap4/agents:latest`, and Docker lends it to the
container, read-only. No image is built for a repository and an agent together.

- **No folder of this machine** is in the container. The agent works on the copy in the image, and the files that it changed
  go into the checkout afterwards, where they are measured like the patch of a model. A new test in a folder that
  `.gitignore` covers counts too.
- **No way out except the model.** The calls go through a small second container to TestMap, which passes them on to the one
  server of the config. No website can be reached. Searching the web is switched off in Claude Code and Codex too, because the
  model's server would do it for them. The packages are in the image already, and a new one is restored later, when
  the attempt is measured.
- **No key.** TestMap adds it on the way, so the agent can't read it. TestMap counts the
  [tokens](components/measurements.md#tokens) there too.
- **No later commits.** The history in the container ends at the pinned commit, with the tags up to there.
- **Providers:** OpenAI, Anthropic, Ollama, and every server that copies OpenAI's interface. Google and Amazon aren't passed on.
- **When the attempt says that the container can't reach TestMap,** a firewall on this machine blocks Docker's own network. On
  Linux, allow connections from `docker0`.

Docker needs its containerd image store to lend one image to another container. TestMap was tried with Docker 29, where new
installations and Docker Desktop have it. After an upgrade from an older one, turn it on in Docker Desktop under General, or with
`"features": {"containerd-snapshotter": true}` in Docker's `daemon.json`. That hides the images that were built before, so do it
before a study. Without it, these agents count as unavailable, and the log says why.

Aider, Copilot CLI, Gemini CLI and OpenHands still run in an image of their own with its own .NET, in the checkout on this
machine, with a network and with their key. So don't compare the two kinds in one study.

### Side by side

`MaxConcurrency` repositories go on at once, and share the machine by one [rule](reference/rules.md#machine): **mutation testing
runs alone,** because a busier machine makes more mutants time out, and a timeout counts as detected. Agents have processors of
their own, so neither waits for the other. With 12 processors and 32 GB for Docker, that is without any setting:

| For | Processors | At once |
|---|---|---|
| TestMap and Docker | 2 | |
| agents | 3, two for each | 1 |
| mutation testing | the other 7 | 1, and no build or test beside it |
| builds and tests | the same 7, four for each | 1 |

- **For more agents at once,** raise `AgentProcessors` or lower `ProcessorsPerAgent`. Mutation testing gets what is left.
- **Without agents,** set `AgentProcessors` to `0`. Mutation testing and builds then have their processors too.
- **Change it before a study, not in one.** The limits belong to what an experiment was measured with. On another machine, or
  after Docker Desktop got more memory, an experiment that is under way stops and says so.
- **`container-runs.csv` in the output folder** has every container: when it started and ended, its limits, how long it waited,
  and what ran beside it.
- **Two runs of TestMap at once** don't know of each other, and neither does anything else on the machine. Measure with one.
- **A Windows container** gets a number of processors but can't be kept to certain ones, so there an agent and mutation testing
  share them.

### Fixed versions

The Dockerfiles name an exact version of everything that can change a result: the .NET image by its
digest, the .NET SDKs, Stryker, `dotnet-coverage`, ReportGenerator, Node, uv and each agent tool. Building
an image again gives the same tools.

To see what an image has:

```powershell
docker run --rm testmap4/validation-sdk-all:latest dotnet tool list --global
docker run --rm testmap4/validation-sdk-all:latest dotnet --list-sdks
```

To move to a newer version, change it in `TestMap/Docker/validation/linux`, in `validation/windows` and,
for .NET, in `agentic-tools/testmap-dotnet-agent-base`, and run `setup`. For .NET, also change `KnownSdks` in
`TestMap.Core/Rules/ImageRules.cs` and `BaseImage` in `RepositoryImageRecipe.cs`. The unit tests check that all of
them agree. Saved images stay, and only the layer with that tool is built again. Do it between studies, never during one:
another Stryker makes other mutants, so the next `experiment` collects the repository again, and one that is going on stops.

Not fixed: the packages of the Linux distribution (Python, git), the Visual Studio Build Tools in the
Windows image, and the npm packages that Claude, Codex, Copilot and Gemini bring along.

## First Example Run

Start with a small candidate limit and one target repository.

```powershell
dotnet run --project .\TestMap\TestMap.csproj -- check-projects --file .\TestMap\Data\example.yaml
dotnet run --project .\TestMap\TestMap.csproj -- collect-tests --config .\TestMap\Config\default-config.json
dotnet run --project .\TestMap\TestMap.csproj -- experiment --config .\TestMap\Config\default-config.json
```

For quick experiments, set:

```json
{
  "ExperimentConfig": {
    "CandidateLimit": 1,
    "BudgetModes": ["pass-at1"],
    "Evaluation": {
      "TestMap": { "Enabled": true },
      "Tools": { "Enabled": false }
    }
  }
}
```

## Output

Look under `RuntimeConfig.FilePaths.OutputDirPath` for:

- per-project SQLite databases
- generated experiment CSVs
- tool-attempt artifacts
- prompt, task-card, stdout, stderr, and JSONL logs for tool runs

To calculate with a finished study, write it as [plain tables](reference/tables.md):

```powershell
dotnet run --project .\TestMap\TestMap.csproj -- export tables --config <config> --output <a new folder>
```

To list the repository's tests that add nothing to the others ([what it says](components/measurements.md#redundant-tests)):

```powershell
dotnet run --project .\TestMap\TestMap.csproj -- redundant-tests --config <config> --output <a new CSV file>
```

## Pinned Target Setup

1. Create a manifest from a fixed source file or one GitHub repository URL.
2. Archive the source/rejection bundle for schema 1 or the resolution-record/manifest bundle for
   schema 3.
3. Run `targets verify` with the credentials and network policy used for the pilot.
4. Review every non-`Available` row before starting the experiment.
5. Keep revision workspaces under a TestMap-controlled temporary root.

An existing workspace is reused only when it is a valid repository with the expected origin, no
uncommitted changes, and the requested commit available. TestMap does not discard researcher changes
during initial materialization.

A run has its workspace and the folder of its database for itself until it ends, whichever command it is. A second one on the same
revision stops with `WorkspaceBusy` and names the first: its command, process, machine and start. Wait for it, or give the second
run another `TempDirPath` and another `OutputDirPath`. A run that crashed stops nobody.

TestMap discards changes only after an interrupted run. While `experiment` or `generate-tests` runs, it holds a
`<commit>.experiment` file beside the workspace. If the process dies mid-attempt that file stays
behind, and the next start discards the attempt's leftovers, logs what it discarded, and repeats the
attempt. If another process still holds the file, the target is reported as `WorkspaceBusy`.
