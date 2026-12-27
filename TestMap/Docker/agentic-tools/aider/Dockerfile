FROM testmap4/dotnet-agent-base:0.1

ARG AIDER_VERSION=0.86.2

# Resolve dependencies as they stood when the full evaluation's images were first built.
# Pinning the tool alone is not enough: a rebuild otherwise pulls the newest litellm,
# authlib and friends, which broke openhands and mini-swe-agent in December 2026.
ARG UV_EXCLUDE_NEWER=2026-11-16T00:00:00Z

# Install Aider using uv. The version is pinned so an evaluation sweep cannot
# silently change tool behaviour partway through; bump it deliberately.
RUN if [ "$AIDER_VERSION" = "latest" ]; then \
      uv tool install --exclude-newer "${UV_EXCLUDE_NEWER}" aider-chat; \
    else \
      uv tool install --exclude-newer "${UV_EXCLUDE_NEWER}" "aider-chat==${AIDER_VERSION}"; \
    fi

# Shared runner helper and Aider-specific execution script.
COPY common/agent-runner-lib.sh /runner/common/agent-runner-lib.sh
COPY aider/run-aider.sh /runner/run-aider.sh

RUN chmod +x /runner/common/agent-runner-lib.sh /runner/run-aider.sh

WORKDIR /workspace

USER testmap-agent

ENTRYPOINT ["/runner/run-aider.sh"]
