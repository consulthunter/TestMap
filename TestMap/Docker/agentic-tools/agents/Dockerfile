# The agents, for a container of any repository's own image. Docker connects /opt/testmap-agents of this image to it,
# read-only, so it has no .NET and no system of its own, and everything in it has to work from that one folder. The
# system it runs on is Linux with glibc, which Microsoft's images for .NET have.
#
# The versions are fixed, so an evaluation can't change its tools halfway. Change one on purpose.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build

ARG CLAUDE_CODE_VERSION=2.1.233
ARG CODEX_CLI_VERSION=0.147.0
ARG MINI_SWE_AGENT_VERSION=2.4.6
ARG PYTHON_VERSION=3.12.11

# The packages of mini-swe-agent as they were when the full evaluation's images were first built. With newer ones it
# stopped working in December 2026.
ARG UV_EXCLUDE_NEWER=2026-11-16T00:00:00Z

ENV AGENTS=/opt/testmap-agents
RUN mkdir -p $AGENTS/bin $AGENTS/run

# The checksums are the ones in https://nodejs.org/dist/v22.24.0/SHASUMS256.txt.
RUN case "$(dpkg --print-architecture)" in \
      amd64) node_arch=x64; node_sha256=041b90ba23e6cdf953295aa9eb437e4eba1e161eb492d52b63c1860ae428a463 ;; \
      arm64) node_arch=arm64; node_sha256=c43161714546e5d65752727747aa2cec49248b03429bc26d406a8c1b097cee85 ;; \
      *) echo "No Node build is set for $(dpkg --print-architecture)" >&2; exit 1 ;; \
    esac \
    && curl -fsSL "https://nodejs.org/dist/v22.24.0/node-v22.24.0-linux-${node_arch}.tar.gz" -o /tmp/node.tar.gz \
    && echo "${node_sha256}  /tmp/node.tar.gz" | sha256sum --check - \
    && mkdir $AGENTS/node \
    && tar -xzf /tmp/node.tar.gz -C $AGENTS/node --strip-components=1 --no-same-owner \
    && ln -s ../node/bin/node $AGENTS/bin/node

RUN PATH="$AGENTS/node/bin:$PATH" npm install -g --prefix $AGENTS/npm \
      @anthropic-ai/claude-code@${CLAUDE_CODE_VERSION} \
      @openai/codex@${CODEX_CLI_VERSION} \
    && ln -s ../npm/bin/claude $AGENTS/bin/claude \
    && ln -s ../npm/bin/codex $AGENTS/bin/codex

COPY --from=ghcr.io/astral-sh/uv:0.14.0@sha256:63f073253f2826c7776cfd6072c08003422c4ada0ed87c7edc734ad2358f2c7f /uv /usr/local/bin/uv

# litellm needs its proxy extra for modules that every call of a model imports.
RUN export UV_PYTHON_INSTALL_DIR=$AGENTS/python UV_TOOL_DIR=$AGENTS/uv UV_TOOL_BIN_DIR=$AGENTS/bin \
    && uv python install ${PYTHON_VERSION} \
    && uv tool install --managed-python --python ${PYTHON_VERSION} --exclude-newer "${UV_EXCLUDE_NEWER}" \
         "mini-swe-agent==${MINI_SWE_AGENT_VERSION}" --with "litellm[proxy]" \
    && $AGENTS/uv/mini-swe-agent/bin/python -c "import litellm.responses.mcp.chat_completions_handler"

COPY common/agent-runner-lib.sh agents/run/*.sh $AGENTS/run/

FROM scratch

# TestMap reads it to find out which agents run this way.
LABEL testmap.agents="claude codex mini-swe-agent"
COPY --from=build /opt/testmap-agents /opt/testmap-agents
