#!/usr/bin/env bash
# aider/run-aider.sh

set -euo pipefail

source /runner/common/agent-runner-lib.sh

require_file /attempt/prompt.md

mkdir -p /attempt

# Optional:
#   AIDER_MODEL="sonnet" | "openai/gpt-4.1" | "anthropic/claude-sonnet-4-5" | etc.
#   AIDER_YES=true | false
#   AIDER_AUTO_COMMITS=true | false
#   AIDER_EXTRA_ARGS="..."
#
# Expected auth env depends on model provider:
#   OPENAI_API_KEY
#   ANTHROPIC_API_KEY
#   GEMINI_API_KEY
#   etc.

write_metadata_start
capture_git_before
record_version "aider" "aider --version"

cd /workspace

AIDER_ARGS=()

if [ -n "${AIDER_MODEL:-}" ]; then
  AIDER_ARGS+=(--model "${AIDER_MODEL}")
fi

# For scripted evaluation, avoid interactive confirmations.
if [ "${AIDER_YES:-true}" = "true" ]; then
  AIDER_ARGS+=(--yes-always)
fi

# I would usually disable auto-commits for the experiment because TestMap
# captures the diff itself. Enable only if you intentionally want Aider commits.
if [ "${AIDER_AUTO_COMMITS:-false}" = "false" ]; then
  AIDER_ARGS+=(--no-auto-commits)
fi

# Keep output/logging predictable.
AIDER_ARGS+=(--no-pretty)
AIDER_ARGS+=(--exit)
AIDER_ARGS+=(--no-gitignore)

# Aider edits only files that are in its chat. A model asks for a missing file by naming it, and
# aider adds it only when the name is relative to the repository. The prompt names files as
# /workspace/..., so a model that repeats that path gets no file, and the attempt ends with no
# change. Open the prompt's test file at launch instead. The "Test project:" line just before it
# marks TestMap's own header, so the same text inside quoted source code is never picked up.
prompt_test_file() {
  awk '
    { sub(/\r$/, "") }
    previous ~ /^Test project: / && /^Test file: \/workspace\// {
      sub(/^Test file: \/workspace\//, "")
      print
      exit
    }
    { previous = $0 }' /attempt/prompt.md
}

FILE_ARGS=()
TEST_FILE="$(prompt_test_file)"
NEW_FILE=""
if [ -n "$TEST_FILE" ] && [ ! -e "/workspace/$TEST_FILE" ] \
   && tr -d '\r' < /attempt/prompt.md | grep -cxF "The test file doesn't exist yet. Create it." > /dev/null; then
  NEW_FILE="/workspace/$TEST_FILE"
  mkdir -p "$(dirname "$NEW_FILE")"
  : > "$NEW_FILE"
fi
if [ -n "$TEST_FILE" ] && [ -f "/workspace/$TEST_FILE" ]; then
  FILE_ARGS+=(--file "$TEST_FILE")
fi
# Records what was opened (empty when nothing was), which also tells these attempts apart from
# earlier ones that started with no file in the chat.
printf '%s' "${FILE_ARGS[1]:-}" > /attempt/opened-files.txt

EXTRA_ARGS=()
if [ -n "${AIDER_EXTRA_ARGS:-}" ]; then
  # Intentional splitting for experiment-controlled arguments.
  # Do not set AIDER_EXTRA_ARGS from untrusted input.
  # shellcheck disable=SC2206
  EXTRA_ARGS=(${AIDER_EXTRA_ARGS})
fi

{
  echo "aider ${AIDER_ARGS[*]} ${EXTRA_ARGS[*]} ${FILE_ARGS[*]} --message-file /attempt/prompt.md"
} > /attempt/command.txt

cat > /attempt/runner-env.txt <<EOF
TOOL_ID=aider
AIDER_MODEL=${AIDER_MODEL:-}
AIDER_YES=${AIDER_YES:-true}
AIDER_AUTO_COMMITS=${AIDER_AUTO_COMMITS:-false}
WORKSPACE=/workspace
ATTEMPT=/attempt
EOF

set +e

aider \
  "${AIDER_ARGS[@]}" \
  "${EXTRA_ARGS[@]}" \
  "${FILE_ARGS[@]}" \
  --message-file /attempt/prompt.md \
  > /attempt/aider.stdout.log \
  2> /attempt/aider.stderr.log

EXIT_CODE=$?

set -e

# An empty file isn't something that the agent wrote.
if [ -n "$NEW_FILE" ] && [ -f "$NEW_FILE" ] && [ ! -s "$NEW_FILE" ]; then
  rm "$NEW_FILE"
fi

capture_git_after
write_metadata_end "$EXIT_CODE"

exit "$EXIT_CODE"
