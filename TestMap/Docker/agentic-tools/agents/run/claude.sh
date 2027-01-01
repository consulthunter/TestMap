#!/usr/bin/env bash
set -euo pipefail

source /opt/testmap-agents/run/agent-runner-lib.sh

require_file /attempt/prompt.md

mkdir -p /attempt

write_metadata_start
capture_git_before
record_version "claude" "claude --version"

# Nothing but the model can be reached from here. And the container is thrown away afterwards, which is why Claude Code
# may run without asking as root, as the tests do.
export CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 DISABLE_AUTOUPDATER=1 IS_SANDBOX=1

CLAUDE_ARGS=()
if [ -n "${CLAUDE_MODEL:-}" ]; then
  CLAUDE_ARGS+=(--model "${CLAUDE_MODEL}")
fi

{
  echo "claude -p <prompt.md> ${CLAUDE_ARGS[*]} --permission-mode ${CLAUDE_PERMISSION_MODE:-dontAsk} --output-format stream-json --max-turns ${CLAUDE_MAX_TURNS:-40} --disallowed-tools WebSearch,WebFetch --verbose"
} > /attempt/command.txt

cat > /attempt/runner-env.txt <<EOF
TOOL_ID=claude
CLAUDE_MODEL=${CLAUDE_MODEL:-}
CLAUDE_PERMISSION_MODE=${CLAUDE_PERMISSION_MODE:-dontAsk}
CLAUDE_MAX_TURNS=${CLAUDE_MAX_TURNS:-40}
ANTHROPIC_BASE_URL=${ANTHROPIC_BASE_URL:-}
WORKSPACE=${WORKSPACE}
ATTEMPT=/attempt
EOF

set +e
cd "$WORKSPACE"

# The model's own server would search the web for it, and could find the project's later commits.
CLAUDE_RUN_ARGS=(
  "${CLAUDE_ARGS[@]}"
  --disallowed-tools "WebSearch,WebFetch"
  --permission-mode "${CLAUDE_PERMISSION_MODE:-dontAsk}"
  --output-format stream-json
  --max-turns "${CLAUDE_MAX_TURNS:-40}"
  --debug-file /attempt/claude-debug.log
  --verbose
)

if prompt_fits_in_argv; then
  record_prompt_delivery "argument"
  claude -p "$(cat /attempt/prompt.md)" "${CLAUDE_RUN_ARGS[@]}" \
    > /attempt/claude.events.jsonl \
    2> /attempt/claude.stderr.log
else
  # claude -p reads the prompt from stdin when none is given as an argument.
  record_prompt_delivery "stdin"
  claude -p "${CLAUDE_RUN_ARGS[@]}" < /attempt/prompt.md \
    > /attempt/claude.events.jsonl \
    2> /attempt/claude.stderr.log
fi

EXIT_CODE=$?
set -e

capture_git_after
write_metadata_end "$EXIT_CODE"

exit "$EXIT_CODE"
