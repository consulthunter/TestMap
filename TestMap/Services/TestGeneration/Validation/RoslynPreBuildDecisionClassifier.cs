using Microsoft.CodeAnalysis;
using TestMap.Rules;

namespace TestMap.Services.TestGeneration.Validation;

public static class RoslynPreBuildDecisionClassifier
{
    [Rule(RuleGroup.Outcome, 3, "build-check", "When is a model's test turned down before the build?",
        Steps =
        [
            "The check was skipped, or found no new error in the test file: it is built.",
            "A new syntax error: it isn't built, and the failure category is `MalformedGeneratedCode`.",
            "Only errors about references, assemblies or the test framework: it is built, because the check " +
            "often can't see those and the build can.",
            "Any other new error: it isn't built, and the category is `CompilerSemantic`."
        ],
        Notes =
        [
            "Every error with a number from CS1000 to CS1999 counts as syntax. That includes `CS1061`, a member that " +
            "doesn't exist, and `CS1503`, an argument of the wrong type.",
            "Agents have no such check. Their tests are always built.",
            "`EnableRoslynValidation` in the config switches it off."
        ],
        Recorded = "`generation_attempts`: `failure_stage` is `roslyn-pre-build`, with the category")]
    public static RoslynPreBuildDecision Classify(RoslynGeneratedTestValidationResult validation)
    {
        if (validation.Skipped)
            return Allow("Roslyn validation was skipped; real build remains the authoritative check.");

        var newErrors = validation.NewDiagnostics
            .Where(x => string.Equals(x.Severity, DiagnosticSeverity.Error.ToString(), StringComparison.Ordinal))
            .ToList();

        if (newErrors.Count == 0)
            return Allow("Roslyn reported no new error diagnostics in the modified test file.");

        var syntaxErrors = newErrors.Where(IsSyntaxDiagnostic).ToList();
        if (syntaxErrors.Count > 0)
            return Skip(
                "Roslyn reported high-confidence syntax errors local to the generated/modified test file.",
                GenerationValidationFailureClass.MalformedGeneratedCode);

        var infrastructureErrors = newErrors.Where(IsInfrastructureDiagnostic).ToList();
        if (infrastructureErrors.Count == newErrors.Count)
            return Allow("Roslyn errors were classified as infrastructure/design-time diagnostics; real build remains authoritative.");

        var generatedSemanticErrors = newErrors
            .Where(x => !IsInfrastructureDiagnostic(x))
            .ToList();
        if (generatedSemanticErrors.Count > 0)
            return Skip(
                "Roslyn reported high-confidence generated-code-local semantic errors before build.",
                GenerationValidationFailureClass.CompilerSemantic);

        return Allow("Roslyn diagnostics were ambiguous; real build remains authoritative.");
    }

    private static RoslynPreBuildDecision Allow(string reason)
    {
        return new RoslynPreBuildDecision { ShouldBuild = true, Reason = reason };
    }

    private static RoslynPreBuildDecision Skip(string reason, GenerationValidationFailureClass failureClass)
    {
        return new RoslynPreBuildDecision { ShouldBuild = false, FailureClass = failureClass, Reason = reason };
    }

    internal static bool IsSyntaxDiagnostic(RoslynDiagnosticSnapshot diagnostic)
    {
        return diagnostic.Id.StartsWith("CS1", StringComparison.Ordinal) ||
               diagnostic.Id is "CS1513" or "CS1514" or "CS1519" or "CS1525" or "CS1002";
    }

    internal static bool IsInfrastructureDiagnostic(RoslynDiagnosticSnapshot diagnostic)
    {
        if (diagnostic.Id is "CS0006" or "CS0518")
            return true;

        if ((diagnostic.Id is "CS0103" or "CS0246") &&
            IsKnownTestFrameworkSymbol(ExtractQuotedSymbolName(diagnostic.Message)))
            return true;

        return diagnostic.Message.Contains("predefined type", StringComparison.OrdinalIgnoreCase) ||
               diagnostic.Message.Contains("metadata file", StringComparison.OrdinalIgnoreCase) ||
               diagnostic.Message.Contains("reference", StringComparison.OrdinalIgnoreCase) ||
               diagnostic.Message.Contains("assembly", StringComparison.OrdinalIgnoreCase) ||
               diagnostic.Message.Contains("assets file", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractQuotedSymbolName(string message)
    {
        var start = message.IndexOf('\'');
        if (start < 0) return null;

        var end = message.IndexOf('\'', start + 1);
        return end <= start + 1 ? null : message.Substring(start + 1, end - start - 1);
    }

    private static bool IsKnownTestFrameworkSymbol(string? symbolName)
    {
        if (string.IsNullOrWhiteSpace(symbolName)) return false;

        var normalized = symbolName.EndsWith("Attribute", StringComparison.Ordinal)
            ? symbolName[..^"Attribute".Length]
            : symbolName;

        return normalized is
            "Assert" or
            "Fact" or
            "Theory" or
            "InlineData" or
            "MemberData" or
            "ClassData" or
            "Trait" or
            "Test" or
            "TestCase" or
            "TestCaseSource" or
            "TestMethod" or
            "DataTestMethod" or
            "DataRow" or
            "TestSubject";
    }
}
