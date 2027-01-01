#!/usr/bin/env bash
# common/agent-runner-lib.sh

set -euo pipefail

# Where the repository is: in the repository's own image it is where the image was built, and otherwise
# the checkout of the host is mounted at /workspace.
WORKSPACE="${TESTMAP_WORKSPACE:-/workspace}"

require_file() {
  local path="$1"
  if [ ! -f "$path" ]; then
    echo "Required file missing: $path" >&2
    exit 2
  fi
}

record_version() {
  local name="$1"
  local command="$2"
  bash -lc "$command" > "/attempt/${name}-version.txt" 2>&1 || true
}

configure_git_workspace() {
  git config --global --add safe.directory "$WORKSPACE" >/dev/null 2>&1 || true
}

# Scaffolding written into the workspace by TestMap (.testmap) and by the agent CLIs
# themselves. None of it is an edit to the project under test, so it must not reach
# patch.diff or changed-files.txt: without this an attempt that did no work still reports a
# multi-kilobyte patch. Kept in sync with ExcludedRootDirectories and ExcludedRootPrefixes in
# TestMap/Services/AgentTools/AgentToolChangedPathFilter.cs. A plain (non-glob) pathspec `*`
# also matches `/`, so '.aider.*' covers aider's root-level .aider.chat.history.md,
# .aider.input.history and .aider.tags.cache.v4/ files.
SCAFFOLDING_PATHSPECS=(
  '.'
  ':(exclude).testmap'
  ':(exclude).aider'
  ':(exclude).aider.*'
  ':(exclude).claude'
  ':(exclude).codex'
  ':(exclude).copilot'
  ':(exclude).gemini'
  ':(exclude).openhands'
  ':(exclude).mini-swe-agent'
  ':(exclude).swe-agent'
)

# New source files that the repository's .gitignore covers. Git leaves them out, and then an agent that wrote its
# test there seems to have done nothing. What a build writes isn't an edit.
list_ignored_sources() {
  git -C "$WORKSPACE" ls-files -z --others --ignored --exclude-standard -- '*.cs' \
    ':(exclude,glob)**/bin/**' ':(exclude,glob)**/obj/**' ':(exclude,glob)**/TestResults/**' \
    "${SCAFFOLDING_PATHSPECS[@]:1}" 2>/dev/null || true
}

list_untracked_files() {
  git -C "$WORKSPACE" ls-files --others --exclude-standard -- "${SCAFFOLDING_PATHSPECS[@]}" || true
}

# Writes the whole working tree (tracked edits plus non-ignored untracked files) as a tree
# object through a throwaway index, so the workspace's own index and HEAD are untouched.
snapshot_workspace_tree() {
  local index_file
  index_file="$(mktemp /tmp/testmap-snapshot-index.XXXXXX)" || return 1
  rm -f "$index_file"
  if GIT_INDEX_FILE="$index_file" git -C "$WORKSPACE" read-tree HEAD >/dev/null 2>&1 \
    && GIT_INDEX_FILE="$index_file" git -C "$WORKSPACE" add -A -- "${SCAFFOLDING_PATHSPECS[@]}" >/dev/null 2>&1; then
    list_ignored_sources | GIT_INDEX_FILE="$index_file" git -C "$WORKSPACE" --literal-pathspecs \
      add -f --pathspec-from-file=- --pathspec-file-nul >/dev/null 2>&1 || true
    GIT_INDEX_FILE="$index_file" git -C "$WORKSPACE" write-tree
    local status=$?
    rm -f "$index_file"
    return $status
  fi
  rm -f "$index_file"
  return 1
}

capture_git_before() {
  configure_git_workspace
  git -C "$WORKSPACE" rev-parse HEAD > /attempt/base-commit.txt || true
  git -C "$WORKSPACE" status --short > /attempt/git-before.txt || true
  # The tool's change is measured against this snapshot rather than HEAD, so anything that
  # already differed from HEAD before the tool ran (line-ending conversion, leftovers) is
  # never attributed to the attempt. git-before.txt keeps the pre-existing state visible.
  snapshot_workspace_tree > /attempt/base-tree.txt 2>/dev/null || rm -f /attempt/base-tree.txt
}

# What TestMap puts into the checkout on the host, when the agent didn't work there: the files that are new or
# changed, and the names of those that are gone. A name can have any character but a zero byte.
capture_changes() {
  git -C "$WORKSPACE" diff --name-only --no-renames -z --diff-filter=d "$1" "$2" -- "${SCAFFOLDING_PATHSPECS[@]}" \
    | tar -C "$WORKSPACE" --null --verbatim-files-from --no-recursion -cf /attempt/changes.tar -T -
  git -C "$WORKSPACE" diff --name-only --no-renames -z --diff-filter=D "$1" "$2" -- "${SCAFFOLDING_PATHSPECS[@]}" \
    > /attempt/deleted-files.txt
}

capture_git_after() {
  configure_git_workspace

  # Diff against the commit the workspace started on, not the working tree.
  # Agents frequently stage or commit their work, and a bare "git diff" reports
  # only unstaged changes, so a committed result reads as though the agent
  # produced nothing. Diffing from the base commit captures committed, staged
  # and unstaged changes alike; untracked files are appended separately below.
  local base_commit=""
  if [ -s /attempt/base-commit.txt ]; then
    base_commit="$(tr -d '[:space:]' < /attempt/base-commit.txt)"
  fi
  if [ -z "$base_commit" ] || ! git -C "$WORKSPACE" cat-file -e "${base_commit}^{commit}" 2>/dev/null; then
    base_commit=""
  fi

  git -C "$WORKSPACE" status --short > /attempt/git-after.txt || true
  git -C "$WORKSPACE" rev-parse HEAD > /attempt/head-commit.txt 2>/dev/null || true

  local base_tree="" after_tree=""
  if [ -s /attempt/base-tree.txt ]; then
    base_tree="$(tr -d '[:space:]' < /attempt/base-tree.txt)"
  fi
  if [ -n "$base_tree" ] && git -C "$WORKSPACE" cat-file -e "${base_tree}^{tree}" 2>/dev/null; then
    after_tree="$(snapshot_workspace_tree 2>/dev/null)" || after_tree=""
  fi
  if [ -n "$after_tree" ]; then
    # Tree-to-tree diff: covers committed, staged, unstaged and new untracked files alike.
    git -C "$WORKSPACE" diff --binary "$base_tree" "$after_tree" -- "${SCAFFOLDING_PATHSPECS[@]}" \
      > /attempt/patch.diff || true
    git -C "$WORKSPACE" diff --name-only "$base_tree" "$after_tree" -- "${SCAFFOLDING_PATHSPECS[@]}" \
      | awk 'NF' | sort -u > /attempt/changed-files.txt || true
    if [ -n "${TESTMAP_WORKSPACE:-}" ]; then
      capture_changes "$base_tree" "$after_tree"
    fi
    return 0
  fi

  # Fallback when no snapshot could be taken: diff against the base commit.
  if [ -n "$base_commit" ]; then
    git -C "$WORKSPACE" diff --binary "$base_commit" -- "${SCAFFOLDING_PATHSPECS[@]}" \
      > /attempt/patch.diff || true
  else
    git -C "$WORKSPACE" diff --binary HEAD -- "${SCAFFOLDING_PATHSPECS[@]}" > /attempt/patch.diff \
      || git -C "$WORKSPACE" diff --binary -- "${SCAFFOLDING_PATHSPECS[@]}" > /attempt/patch.diff \
      || true
  fi

  {
    if [ -n "$base_commit" ]; then
      git -C "$WORKSPACE" diff --name-only "$base_commit" -- "${SCAFFOLDING_PATHSPECS[@]}" || true
    else
      git -C "$WORKSPACE" diff --name-only HEAD -- "${SCAFFOLDING_PATHSPECS[@]}" \
        || git -C "$WORKSPACE" diff --name-only -- "${SCAFFOLDING_PATHSPECS[@]}" || true
    fi
    list_untracked_files
  } | awk 'NF' | sort -u > /attempt/changed-files.txt

  while IFS= read -r file_path; do
    [ -n "$file_path" ] || continue
    [ -f "$WORKSPACE/$file_path" ] || continue
    git -C "$WORKSPACE" diff --binary --no-index -- /dev/null "$file_path" >> /attempt/patch.diff 2>/dev/null || true
  done < <(list_untracked_files)
}

# Linux caps a single execve argument at MAX_ARG_STRLEN (32 pages, 128 KiB), so a CLI that
# takes the prompt as one argument ("$(cat prompt.md)") fails with exit 126 "Argument list
# too long" on a large prompt before the tool even starts. Runners keep passing the prompt
# as an argument when it fits, so ordinary attempts are unchanged, and switch to the tool's
# file or stdin input, or to a pointer at the file, only above this limit. The method used is
# written to /attempt/prompt-delivery.txt so analysis can tell the attempts apart.
PROMPT_ARGV_LIMIT_BYTES="${PROMPT_ARGV_LIMIT_BYTES:-120000}"

prompt_fits_in_argv() {
  [ "$(wc -c < /attempt/prompt.md)" -le "$PROMPT_ARGV_LIMIT_BYTES" ]
}

record_prompt_delivery() {
  echo "$1" > /attempt/prompt-delivery.txt
}

# Used only by CLIs that accept the prompt solely as an argument, when the prompt is too large
# to pass that way. The task text itself stays in /attempt/prompt.md, unchanged.
prompt_file_pointer() {
  printf '%s\n' \
    "The complete task for this attempt is in the file /attempt/prompt.md." \
    "It is too large to pass on the command line." \
    "Read that file in full first, then carry out its instructions exactly as if they had been given here."
}

write_metadata_start() {
  date -u +"%Y-%m-%dT%H:%M:%SZ" > /attempt/start-time.txt
}

write_metadata_end() {
  local exit_code="$1"
  echo "$exit_code" > /attempt/exit-code.txt
  date -u +"%Y-%m-%dT%H:%M:%SZ" > /attempt/end-time.txt
}
