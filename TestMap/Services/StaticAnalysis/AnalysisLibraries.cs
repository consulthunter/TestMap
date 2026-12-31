using System.Reflection;
using DotNetCodeMetrics.Core;
using Microsoft.CodeAnalysis.CSharp;
using XNoseNext.Core;

namespace TestMap.Services.StaticAnalysis;

/// <summary>The packages that read the code: another version can find something else in it.</summary>
public static class AnalysisLibraries
{
    /// <summary>Each with its version, in one text.</summary>
    public static string Versions { get; } = string.Join(
        ", ", new[] { typeof(CSharpCompilation), typeof(DotNetCodeMetricsAnalyzer), typeof(TestSmellDetector) }.Select(Describe));

    private static string Describe(Type type)
    {
        var assembly = type.Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
                      assembly.GetName().Version?.ToString() ?? "unknown";
        // What follows the plus sign names a commit of the package, not another version.
        return $"{assembly.GetName().Name} {version.Split('+')[0]}";
    }
}
