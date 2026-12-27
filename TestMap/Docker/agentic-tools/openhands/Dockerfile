FROM testmap4/dotnet-agent-base:0.1

ARG OPENHANDS_VERSION=1.16.0

# Resolve dependencies as they stood when the full evaluation's images were first built.
# Pinning the tool alone is not enough: a rebuild otherwise pulls the newest litellm,
# authlib and friends, which broke openhands and mini-swe-agent in December 2026.
ARG UV_EXCLUDE_NEWER=2026-11-16T00:00:00Z

# Install OpenHands using uv. The version is pinned so an evaluation sweep cannot
# silently change tool behaviour partway through; bump it deliberately.
RUN if [ "$OPENHANDS_VERSION" = "latest" ]; then \
      uv tool install --exclude-newer "${UV_EXCLUDE_NEWER}" openhands --python 3.12; \
    else \
      uv tool install --exclude-newer "${UV_EXCLUDE_NEWER}" "openhands==${OPENHANDS_VERSION}" --python 3.12; \
    fi

# Shared runner helper and OpenHands-specific execution script.
COPY common/agent-runner-lib.sh /runner/common/agent-runner-lib.sh
COPY openhands/run-openhands.sh /runner/run-openhands.sh

RUN chmod +x /runner/common/agent-runner-lib.sh /runner/run-openhands.sh

WORKDIR /workspace

USER testmap-agent

ENTRYPOINT ["/runner/run-openhands.sh"]
