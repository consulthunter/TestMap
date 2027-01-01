namespace TestMap.Services.StaticAnalysis;

/// <summary>
/// A global.json whose SDK version was left out of account while its projects were loaded.
/// </summary>
/// <param name="GlobalJsonPath">The global.json file.</param>
/// <param name="RequestedSdk">What it asks for, such as <c>8.0.100 (rollForward: disable)</c>.</param>
/// <param name="UsedSdk">The SDK that loaded the projects instead.</param>
public sealed record IgnoredSdkPin(string GlobalJsonPath, string RequestedSdk, string UsedSdk);
