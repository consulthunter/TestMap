FROM mcr.microsoft.com/dotnet/sdk:10.0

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
    && ./dotnet-install.sh --channel 9.0 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --channel 8.0 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --channel 7.0 --install-dir /usr/share/dotnet \
    && ./dotnet-install.sh --channel 6.0 --install-dir /usr/share/dotnet

# Make sure dotnet CLI can see all SDKs
ENV DOTNET_ROOT=/usr/share/dotnet
ENV PATH="${DOTNET_ROOT}:${PATH}"

# Install Stryker globally
RUN dotnet tool install -g dotnet-stryker
RUN dotnet tool install -g dotnet-coverage
RUN dotnet tool install --global dotnet-reportgenerator-globaltool
ENV PATH="${PATH}:/root/.dotnet/tools"
ENV PYTHONPATH="/app/runner/src"

# Install Python for the TestMap runner
RUN apt-get update && apt-get install -y python3 \
    && rm -rf /var/lib/apt/lists/*
    
# Add runner
RUN mkdir -p /app/runner/src
COPY runner/src/testmap_runner /app/runner/src/testmap_runner