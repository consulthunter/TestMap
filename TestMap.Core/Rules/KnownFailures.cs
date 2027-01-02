namespace TestMap.Rules;

/// <summary>
/// The messages that name the cause of a failed run. The list is read from top to bottom and the first entry
/// with a message in the log wins, so an earlier entry hides a later one.
/// </summary>
public static class KnownFailures
{
    public static IReadOnlyList<KnownFailure> All { get; } =
    [
        new(
            "infrastructure",
            "docker_engine_failure",
            "Docker failed before the project build or test workflow could start.",
            "Verify the Docker daemon/context is available and that the selected container context is running.",
            "docker",
            [
                "Cannot connect to the Docker daemon",
                "error during connect",
                "The system cannot find the file specified",
                "no such host"
            ]),
        new(
            "build",
            "build_time_limit",
            "The build took longer than its time limit.",
            "Raise Docker.Limits.BuildMinutes in the config if the repository really needs that long.",
            "build",
            ["Time limit reached: build-"]),
        new(
            "test",
            "test_time_limit",
            "The tests took longer than their time limit, and left no results.",
            "Look for a test that waits for a network, a console or a device. Raise Docker.Limits.TestMinutes in the config if the tests really need that long.",
            "test",
            ["Time limit reached: tests"]),
        new(
            "restore",
            "package_restore_failure",
            "NuGet package restore failed.",
            "Check package sources, feed credentials, network access, and whether the package/version exists for the selected target framework.",
            "restore",
            [
                "NU1101",
                "NU1102",
                "NU1301",
                "NU1302",
                "NU1303",
                "NU1304",
                "Unable to find package",
                "Unable to load the service index",
                "Response status code does not indicate success: 401",
                "Response status code does not indicate success: 403"
            ]),
        new(
            "build",
            "image_dependency_missing",
            "The container image is missing a required build dependency.",
            "Add the missing tool or runtime to the image. For Mono-based projects, install Mono/MSBuild/NuGet support in the container image.",
            "image",
            [
                "mono: command not found",
                "mono: not found",
                "msbuild: command not found",
                "xbuild: command not found",
                "nuget: command not found",
                "No such file or directory: mono"
            ]),
        new(
            "build",
            "platform_mismatch",
            "The project requires Windows-specific targeting or workloads that are not available in the current container.",
            "Run the project in a Windows container or enable the required Windows targeting packs/workloads for the selected SDK image.",
            "build",
            [
                "NETSDK1100",
                "NETSDK1136",
                "WindowsDesktop",
                "UseWPF",
                "UseWindowsForms",
                "Microsoft.NET.Sdk.WindowsDesktop"
            ]),
        new(
            "build",
            "sdk_or_workload_missing",
            "The required .NET SDK, workload, or imported build targets are missing.",
            "Install the matching SDK/workload in the image or align the image SDK with the project's global.json and imported targets.",
            "build",
            [
                "MSB4019",
                "NETSDK1147",
                "The SDK '",
                "Workload installation failed",
                "was not found. Install the",
                "It was not possible to find any installed .NET SDKs"
            ]),
        new(
            "build",
            "compilation_failure",
            "The project restored, but compilation failed.",
            "Inspect the compiler errors and project references. The source or target framework configuration likely needs to be fixed before tests can run.",
            "build",
            [
                "Build FAILED.",
                ": error CS",
                ": error MSB",
                ": error NU",
                "CSC : error"
            ]),
        new(
            "test",
            "test_execution_failure",
            "The build completed, but test execution failed before producing usable results.",
            "Inspect test host startup, adapter availability, and test framework configuration inside the container.",
            "test",
            [
                "Test Run Aborted",
                "The active test run was aborted",
                "No test is available",
                "testhost",
                "Could not find testhost"
            ]),
        new(
            "coverage",
            "coverage_collection_failure",
            "Coverage collection failed inside the container.",
            "Ensure the configured collector is installed and compatible with the project. For cross-platform runs, prefer the XPlat/Coverlet collector when available.",
            "coverage",
            [
                "Could not find data collector",
                "XPlat Code Coverage",
                "Unable to find a datacollector with friendly name",
                "coverage"
            ])
    ];
}

/// <param name="Stage">How far the run got. It decides the failure kind of an attempt.</param>
/// <param name="Source">The tool that wrote the message.</param>
/// <param name="Messages">Texts looked for anywhere in the log, without regard to case.</param>
public sealed record KnownFailure(
    string Stage,
    string Category,
    string Summary,
    string Remediation,
    string Source,
    IReadOnlyList<string> Messages);
