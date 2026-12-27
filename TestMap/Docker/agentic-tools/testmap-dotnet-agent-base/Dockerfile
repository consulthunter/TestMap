# Every version below is fixed, for the reason given in Docker/validation/linux/Dockerfile. The .NET SDKs are
# the ones of the validation image, so an agent builds with what its tests are then measured on.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60

WORKDIR /workspace

# Allow repos with global.json to roll forward across installed SDKs.
ENV DOTNET_ROLL_FORWARD=latestMajor
# Agents build the same pinned targets as the validation image, so restores must not depend on
# advisories published after the pin; see Docker/validation/linux/Dockerfile.
ENV NuGetAudit=false
ENV DOTNET_ROOT=/usr/share/dotnet
ENV PATH="${DOTNET_ROOT}:${PATH}"

# Basic tools for agent execution, .NET projects, Node-based CLIs, and Python/uv-based CLIs.
RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates \
    curl \
    wget \
    git \
    jq \
    ripgrep \
    unzip \
    bash \
    procps \
    python3 \
    python3-venv \
    python3-pip \
    && rm -rf /var/lib/apt/lists/*

# Install a current Node runtime for Node-based agent CLIs. The distribution's own
# package is Node 18 in this base image, which is too old for Gemini CLI. The checksums are the
# ones in https://nodejs.org/dist/v22.24.0/SHASUMS256.txt.
RUN case "$(dpkg --print-architecture)" in \
      amd64) node_arch=x64; node_sha256=041b90ba23e6cdf953295aa9eb437e4eba1e161eb492d52b63c1860ae428a463 ;; \
      arm64) node_arch=arm64; node_sha256=c43161714546e5d65752727747aa2cec49248b03429bc26d406a8c1b097cee85 ;; \
      *) echo "No Node build is set for $(dpkg --print-architecture)" >&2; exit 1 ;; \
    esac \
    && curl -fsSL "https://nodejs.org/dist/v22.24.0/node-v22.24.0-linux-${node_arch}.tar.gz" -o /tmp/node.tar.gz \
    && echo "${node_sha256}  /tmp/node.tar.gz" | sha256sum --check - \
    && tar -xzf /tmp/node.tar.gz -C /usr/local --strip-components=1 --no-same-owner \
    && rm /tmp/node.tar.gz \
    && node --version \
    && npm --version

# Install multiple .NET SDK channels so repositories with older global.json files can build.
RUN wget https://dot.net/v1/dotnet-install.sh -O /tmp/dotnet-install.sh \
    && chmod +x /tmp/dotnet-install.sh \
    && /tmp/dotnet-install.sh --version 9.0.321 --install-dir /usr/share/dotnet \
    && /tmp/dotnet-install.sh --version 8.0.428 --install-dir /usr/share/dotnet \
    && /tmp/dotnet-install.sh --version 7.0.410 --install-dir /usr/share/dotnet \
    && /tmp/dotnet-install.sh --version 6.0.428 --install-dir /usr/share/dotnet \
    && rm /tmp/dotnet-install.sh

# Install uv for Python-based agent tools such as OpenHands and mini-SWE-agent.
# Install into a shared location so tool images can run as a non-root user.
COPY --from=ghcr.io/astral-sh/uv:0.14.0@sha256:63f073253f2826c7776cfd6072c08003422c4ada0ed87c7edc734ad2358f2c7f /uv /uvx /usr/local/bin/

# Python agent CLIs installed by uv tool go here.
ENV UV_TOOL_DIR=/opt/uv-tools
ENV UV_TOOL_BIN_DIR=/opt/uv-tools/bin
ENV PATH="${UV_TOOL_BIN_DIR}:${PATH}"

# Reduce noisy first-run behavior.
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
ENV DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
ENV NUGET_XMLDOC_MODE=skip

# Agent containers should execute as non-root. Tool-specific images keep their
# install steps as root, then switch to this user at the end of their Dockerfile.
ARG TESTMAP_AGENT_UID=10001
ARG TESTMAP_AGENT_GID=10001
RUN groupadd --gid ${TESTMAP_AGENT_GID} testmap-agent \
    && useradd --uid ${TESTMAP_AGENT_UID} --gid ${TESTMAP_AGENT_GID} \
      --create-home --home-dir /home/testmap-agent --shell /bin/bash testmap-agent \
    && mkdir -p /home/testmap-agent/.cache /home/testmap-agent/.config /home/testmap-agent/.local/share \
    && mkdir -p /workspace /attempt /runner ${UV_TOOL_DIR} \
    && chown -R testmap-agent:testmap-agent \
      /home/testmap-agent /workspace /attempt /runner ${UV_TOOL_DIR}

ENV HOME=/home/testmap-agent
ENV XDG_CACHE_HOME=/home/testmap-agent/.cache
ENV XDG_CONFIG_HOME=/home/testmap-agent/.config
ENV XDG_DATA_HOME=/home/testmap-agent/.local/share

# Shared runner utilities are copied by tool-specific images using the agentic-tools build context.
# Expected runtime mounts:
#   /workspace -> repository checkout
#   /attempt   -> task card, prompt, logs, metadata, patch

WORKDIR /workspace
