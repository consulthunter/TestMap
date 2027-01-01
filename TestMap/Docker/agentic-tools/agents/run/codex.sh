#!/usr/bin/env bash
set -euo pipefail

source /opt/testmap-agents/run/agent-runner-lib.sh

require_file /attempt/prompt.md

mkdir -p /attempt

write_metadata_start
capture_git_before
record_version "codex" "codex --version"

# Everything that Codex keeps goes into folders of its own.
export CODEX_HOME="${CODEX_HOME:-/tmp/codex-home}"
export XDG_CONFIG_HOME="${XDG_CONFIG_HOME:-/tmp/codex-xdg-config}"
export XDG_DATA_HOME="${XDG_DATA_HOME:-/tmp/codex-xdg-data}"
export XDG_STATE_HOME="${XDG_STATE_HOME:-/tmp/codex-xdg-state}"
mkdir -p "$CODEX_HOME" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_STATE_HOME"

# A provider of its own, and not OpenAI's with another address: Codex talks to that one in ways that TestMap's proxy
# doesn't pass on. The key in the variable isn't a real one.
#
# No web search either: the model's own server would do it, and could find the project's later commits.

set +e
cd "$WORKSPACE"

codex exec - \
  --cd "$WORKSPACE" \
  --ignore-user-config \
  --sandbox danger-full-access \
  --json \
  --output-last-message /attempt/final-message.md \
  -c model_provider="testmap" \
  -c model_providers.testmap.name="TestMap" \
  -c model_providers.testmap.base_url="${OPENAI_BASE_URL}" \
  -c model_providers.testmap.env_key="OPENAI_API_KEY" \
  -c model_providers.testmap.wire_api="responses" \
  -m "${CODEX_MODEL:-gpt-5.3-codex}" \
  -c approval_policy="never" \
  -c web_search="disabled" \
  -c model_reasoning_effort="${CODEX_REASONING_EFFORT:-high}" \
  -c model_reasoning_summary="${CODEX_REASONING_SUMMARY:-auto}" \
  -c sandbox_workspace_write.network_access="${CODEX_NETWORK_ACCESS:-true}" \
  < /attempt/prompt.md \
  > /attempt/codex.events.jsonl \
  2> /attempt/codex.stderr.log

EXIT_CODE=$?
set -e

capture_git_after
write_metadata_end "$EXIT_CODE"

exit "$EXIT_CODE"
