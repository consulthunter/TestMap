# Every version below is fixed, so that the same Dockerfile gives the same tools on any day. Another Stryker
# makes other mutants, and other mutants give other scores. Docs/SETUP.md says how to change one.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60

WORKDIR /app

# Use latest major roll-forward to allow global.json flexibility
ENV DOTNET_ROLL_FORWARD=latestMajor

# Targets are pinned to a commit, but NuGet audit checks packages against today's advisory
# feed, so a project with TreatWarningsAsErrors stops restoring once an advisory is published
# after its pin (NU1901-NU1904). MSBuild reads environment variables as properties, so this
# turns the audit off for every restore unless a project sets NuGetAudit itself.
ENV NuGetAudit=false

# Install multiple SDKs and ensure DOTNET_ROOT is set
RUN wget https://dot.net/v1/dotnet-install.sh -O dotnet-install.sh \
    && chmod +x dotnet-install.sh \
    && ./dotnet-install.sh --version 9.0.321 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --version 8.0.428 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --version 7.0.410 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --version 6.0.428 --install-dir /usr/share/dotnet

# Make sure dotnet CLI can see all SDKs
ENV DOTNET_ROOT=/usr/share/dotnet
ENV PATH="${DOTNET_ROOT}:${PATH}"

# Install Stryker and the coverage tools globally
RUN dotnet tool install -g dotnet-stryker --version 5.2.0
RUN dotnet tool install -g dotnet-coverage --version 18.12.0
RUN dotnet tool install -g dotnet-reportgenerator-globaltool --version 5.6.4
# TestMap compares this with the tools in a saved image. Keep the versions equal to the lines above.
LABEL testmap.tools="dotnet-stryker 5.2.0, dotnet-coverage 18.12.0, dotnet-reportgenerator-globaltool 5.6.4"
ENV PATH="${PATH}:/root/.dotnet/tools"

# Python runs the steps of a plan. TestMap puts the script and the plan into each container.
# Older versions of Microsoft's coverage tool leave an empty file without libxml2.
RUN apt-get update && apt-get install -y python3 libxml2 \
    && rm -rf /var/lib/apt/lists/*
