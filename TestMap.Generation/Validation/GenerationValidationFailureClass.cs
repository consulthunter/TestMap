namespace TestMap.Generation.Validation;

public enum GenerationValidationFailureClass
{
    MalformedGeneratedCode,
    BadInsertion,
    Infrastructure,
    PreExistingDiagnostics,
    AccessStrategyViolation,
    CompilerSemantic,
    Runtime,
    Assertion
}
