using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Generation.Prompts;

/// <summary>What a model is asked to do with a test that is there.</summary>
/// <param name="Instruction">The sentence of the task that says what to do.</param>
/// <param name="Constraints">What the answer may not do.</param>
public sealed record TestChangeRequest(TestToChange Test, string Instruction, IReadOnlyList<string> Constraints);

/// <summary>The prompts for changing a test that is there. Those for adding one are in <see cref="TestGenerationPipelineService"/>.</summary>
internal static class TestChangePrompts
{
    /// <summary>What these prompts look like. It goes up when they change.</summary>
    public const string Version = "test-change-v1";

    public static string First(TestChangeRequest change, TestGenerationRequest request)
    {
        return $$"""
            Change one existing {{NameOf(request.TestFramework)}} test. Your answer takes its place in the test file.

            Task: {{change.Instruction}}

            The test, {{change.Test.Name}}:
            {{change.Test.Code}}

            What is wrong with it:
            {{change.Test.Problem}}

            A method that it tests:
            {{request.MethodBody}}

            The whole test file:
            {{request.TestFileContents}}

            {{Format(change)}}
            """;
    }

    public static string Repair(TestChangeRequest change, TestRepairRequest request)
    {
        var (whatHappened, whatToDo, title) = request.Reason switch
        {
            RepairReason.NotApplied => (
                "Your last answer could not be put into the test file, so nothing was built or run.",
                "Return an answer that can be.",
                "Why it could not"),
            RepairReason.NotBuilt => (
                "Your last answer was put into the test file, and the code did not compile.",
                "Fix what the compiler says, and nothing else.",
                "Build errors"),
            RepairReason.Failed => (
                "Your last answer compiled, and then a test did not pass.",
                "Correct the test, so that it passes and still checks all that the original checks.",
                "Test run output"),
            RepairReason.PassedWithoutGain => (
                "With your last answer every test passes, but it does not do yet what the task asks for.",
                "Return an answer that does.",
                "What does not hold"),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Reason, null)
        };
        var notBuilt = request.Reason == RepairReason.NotBuilt;
        return $$"""
            {{whatHappened}} {{whatToDo}}
            Each answer goes into the original test file shown below, and not on top of your last one.

            Task: {{change.Instruction}}

            The original test, {{change.Test.Name}}:
            {{change.Test.Code}}

            What is wrong with it:
            {{change.Test.Problem}}

            A method that it tests:
            {{request.MethodBody}}

            The original test file:
            {{request.TestFileContents}}{{Block("The test file with your last answer", notBuilt ? request.ModifiedTestFileContents : null)}}

            Your last answer:
            {{request.GeneratedTest}}

            {{title}}:
            {{request.ErrorLogs}}{{Block("The errors of the compiler as data", notBuilt ? request.StructuredErrors : null)}}{{Block(null, request.PriorAttemptsSummary)}}

            {{Format(change)}}
            """;
    }

    private static string Format(TestChangeRequest change)
    {
        return $$"""
            Rules:
            {{string.Join('\n', change.Constraints.Select(x => $"- {x}"))}}
            - Keep the name {{change.Test.Name}}.

            Return one JSON object, wrapped in ```json fences, and nothing else:

            {
              "usingsToAdd": ["Fully.Qualified.Namespace"],
              "helperMethodsToAdd": ["private static ReturnType HelperName(...) { ... }"],
              "testMethod": "[TestAttribute]\npublic void {{change.Test.Name}}() { ... }",
              "testMethodName": "{{change.Test.Name}}",
              "integrationRationale": "One sentence that says what you changed and why."
            }

            - testMethod: the whole test as it should be, with its attributes.
            - helperMethodsToAdd: members that the test class doesn't have yet, each complete. They can be further tests, when
              the original has to become more than one.
            - usingsToAdd: namespaces that the file doesn't have yet, without "using" and the semicolon. Leave it empty when
              none is needed.
            """;
    }

    private static string Block(string? title, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return title == null ? $"\n\n{text}" : $"\n\n{title}:\n{text}";
    }

    private static string NameOf(string testFramework)
    {
        return testFramework.Length > 0 ? testFramework : "C#";
    }
}
