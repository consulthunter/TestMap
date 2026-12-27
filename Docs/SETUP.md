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
testmap4/dotnet-agent-base:0.1
testmap4/agent-openhands:latest
testmap4/agent-mini-swe-agent:latest
testmap4/agent-aider:latest
testmap4/agent-copilot:latest
```

The exact images needed depend on the commands and tool lanes you run. Validation uses the validation
image. Agent-tool experiments use the corresponding tool images listed under
`RuntimeConfig.Docker.Images.AgentTools`; their Dockerfiles live under
`TestMap/Docker/agentic-tools/`, and the tool images build on `testmap4/dotnet-agent-base`. Codex,
Claude, and Gemini images are also defined there but are not part of the current evaluation.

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
for .NET, in `agentic-tools/testmap-dotnet-agent-base`, and run `setup`. The unit tests check that the
three agree. Do it between studies, never during one: another Stryker makes other mutants.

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

## Pinned Target Setup

1. Create a manifest from a fixed source file or one GitHub repository URL.
2. Archive the source/rejection bundle for schema 1 or the resolution-record/manifest bundle for
   schema 3.
3. Run `targets verify` with the credentials and network policy used for the pilot.
4. Review every non-`Available` row before starting the experiment.
5. Keep revision workspaces under a TestMap-controlled temporary root.

An existing workspace is reused only when it is a valid repository with the expected origin, no
uncommitted changes, and the requested commit available. TestMap does not discard researcher changes
during initial materialization. Concurrent use of the same revision is blocked by an exclusive
workspace lock.

The one exception is an interrupted experiment. While an experiment runs it holds a
`<commit>.experiment` file beside the workspace. If the process dies mid-attempt that file stays
behind, and the next start discards the attempt's leftovers, logs what it discarded, and repeats the
attempt. If another process still holds the file, the target is reported as `WorkspaceBusy`.
