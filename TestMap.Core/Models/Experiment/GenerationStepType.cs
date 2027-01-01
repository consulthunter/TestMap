namespace TestMap.Models.Experiment;

/// <summary>
/// Types of steps in the decomposed test generation process. The numbers are saved as the order of the steps, so they
/// stay the same when a type is removed.
/// </summary>
public enum GenerationStepType
{
    Scenario = 1,
    RoslynValidation = 4,
    MethodName = 5,
    ArrangePlan = 6,
    InputPlan = 7,
    ActionPlan = 8,
    AssertionPlan = 9,
    FinalTest = 10,
    CompileRepair = 11,
    BehaviorRepair = 12
}
