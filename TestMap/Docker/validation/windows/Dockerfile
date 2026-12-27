# escape=`

# Every version below is fixed, so that the same Dockerfile gives the same tools on any day. Another Stryker
# makes other mutants, and other mutants give other scores. Docs/SETUP.md says how to change one.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-windowsservercore-ltsc2022@sha256:e0978bc7d9874916bc92e3f35faa8d3921d56eb4ad5686b2efd86322bea624d4

SHELL ["C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", "-Command"]

WORKDIR /app

ENV DOTNET_ROLL_FORWARD=latestMajor
# Keep restores of pinned targets independent of advisories published after the pin; see the
# Linux validation image.
ENV NuGetAudit=false
ENV PATH="C:\\Git\\cmd;C:\\Program Files\\dotnet;C:\\Python312;C:\\Python312\\Scripts;C:\\Users\\ContainerAdministrator\\.dotnet\\tools;C:\\Windows\\system32;C:\\Windows;C:\\Windows\\System32\\WindowsPowerShell\\v1.0"
ENV PYTHONPATH="C:\\app\\runner\\src"

RUN Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1

RUN Set-ExecutionPolicy Bypass -Scope Process -Force
RUN ./dotnet-install.ps1 -Version 9.0.321 -InstallDir 'C:\Program Files\dotnet'
RUN ./dotnet-install.ps1 -Version 8.0.428 -InstallDir 'C:\Program Files\dotnet'
RUN ./dotnet-install.ps1 -Version 7.0.410 -InstallDir 'C:\Program Files\dotnet'
RUN ./dotnet-install.ps1 -Version 6.0.428 -InstallDir 'C:\Program Files\dotnet'

RUN & 'C:\Program Files\dotnet\dotnet.exe' tool install -g dotnet-stryker --version 5.2.0
RUN & 'C:\Program Files\dotnet\dotnet.exe' tool install -g dotnet-coverage --version 18.12.0
RUN & 'C:\Program Files\dotnet\dotnet.exe' tool install -g dotnet-reportgenerator-globaltool --version 5.6.4

RUN Invoke-WebRequest "https://www.python.org/ftp/python/3.12.2/python-3.12.2-amd64.exe" -OutFile python-installer.exe ; `
    Start-Process python-installer.exe -ArgumentList '/quiet InstallAllUsers=1 TargetDir=C:\Python312 PrependPath=1' -Wait ; `
    Remove-Item python-installer.exe

RUN Invoke-WebRequest "https://github.com/git-for-windows/git/releases/download/v2.53.0.windows.1/PortableGit-2.53.0-64-bit.7z.exe" -OutFile portablegit.exe ; `
    Start-Process .\portablegit.exe -ArgumentList '-y', '-oC:\Git' -Wait ; `
    Remove-Item portablegit.exe ; `
    & 'C:\Git\cmd\git.exe' --version

SHELL ["cmd", "/S", "/C"]

RUN echo Downloading VS Build Tools bootstrapper... `
    && curl.exe -L --fail --show-error --output C:\vs_buildtools.exe https://aka.ms/vs/stable/vs_buildtools.exe `
    && echo Download complete `
    && dir C:\vs_buildtools.exe

RUN echo Installing VS Build Tools... `
    && C:\vs_buildtools.exe --quiet --wait --norestart --nocache `
        --installPath "%ProgramFiles(x86)%\Microsoft Visual Studio\BuildTools" `
        --add Microsoft.VisualStudio.Workload.AzureBuildTools `
        --add Microsoft.VisualStudio.Workload.MSBuildTools `
        --add Microsoft.Net.Component.4.8.SDK `
        --add Microsoft.Net.Component.4.8.TargetingPack `
        --add Microsoft.Net.ComponentGroup.4.8.DeveloperTools `
        --add Microsoft.Net.Component.4.8.1.SDK `
        --add Microsoft.Net.Component.4.8.1.TargetingPack `
        --add Microsoft.Net.ComponentGroup.4.8.1.DeveloperTools `
        --add Microsoft.Net.Component.4.7.2.TargetingPack `
        --add Microsoft.Net.Component.4.7.1.TargetingPack `
        --add Microsoft.Net.Component.4.7.TargetingPack `
        --add Microsoft.Net.Component.4.6.2.TargetingPack `
        --add Microsoft.Net.ComponentGroup.4.6.2-4.7.1.DeveloperTools `
        --add Microsoft.VisualStudio.Component.NuGet.BuildTools `
        --remove Microsoft.VisualStudio.Component.Windows10SDK.10240 `
        --remove Microsoft.VisualStudio.Component.Windows10SDK.10586 `
        --remove Microsoft.VisualStudio.Component.Windows10SDK.14393 `
        --remove Microsoft.VisualStudio.Component.Windows81SDK `
    || IF "%ERRORLEVEL%"=="3010" EXIT 0

RUN echo VS Build Tools install completed `
    && del /q C:\vs_buildtools.exe

SHELL ["C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", "-Command"]

RUN git --version

RUN New-Item -ItemType Directory -Path C:\app\runner\src -Force
COPY runner/src/testmap_runner C:/app/runner/src/testmap_runner/

ENTRYPOINT ["C:\\Program Files (x86)\\Microsoft Visual Studio\\BuildTools\\Common7\\Tools\\VsDevCmd.bat", "&&", "powershell.exe", "-NoLogo", "-ExecutionPolicy", "Bypass"]
