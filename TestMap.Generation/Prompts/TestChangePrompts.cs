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

    /// <summary>The same for those about a group of tests.</summary>
    public const string GroupVersion = "test-group-v1";

    public static string VersionFor(TestChangeRequest change)
    {
        return change.Test.Group == null ? Version : GroupVersion;
    }

    public static string First(TestChangeRequest change, TestGenerationRequest request)
    {
        var isGroup = change.Test.Group != null;
        var opening = isGroup
            ? $"Make a group of existing {NameOf(request.TestFramework)} tests smaller. Your answer takes the place of the whole group in the test file."
            : $"Change one existing {NameOf(request.TestFramework)} test. Your answer takes its place in the test file.";
        return $$"""
            {{opening}}

            Task: {{change.Instruction}}

            {{(isGroup ? "The tests of the group" : $"The test, {change.Test.Name}")}}:
            {{change.Test.Code}}

            {{(isGroup ? AboutTheGroup : "What is wrong with it")}}:
            {{change.Test.Problem}}

            A method that {{(isGroup ? "they test" : "it tests")}}:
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
                change.Test.Group == null
                    ? "Correct the test, so that it passes and still checks all that the original checks."
                    : "Correct it, so that every test passes and they still check all that the original ones check.",
                "Test run output"),
            RepairReason.PassedWithoutGain => (
                "With your last answer every test passes, but it does not do yet what the task asks for.",
                "Return an answer that does.",
                "What does not hold"),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Reason, null)
        };
        var isGroup = change.Test.Group != null;
        var notBuilt = request.Reason == RepairReason.NotBuilt;
        return $$"""
            {{whatHappened}} {{whatToDo}}
            Each answer goes into the original test file shown below, and not on top of your last one.

            Task: {{change.Instruction}}

            {{(isGroup ? "The original tests of the group" : $"The original test, {change.Test.Name}")}}:
            {{change.Test.Code}}

            {{(isGroup ? AboutTheGroup : "What is wrong with it")}}:
            {{change.Test.Problem}}

            A method that {{(isGroup ? "they test" : "it tests")}}:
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

    private const string AboutTheGroup = "What mutation testing found out about them";

    private static string Format(TestChangeRequest change)
    {
        return change.Test.Group == null ? FormatOfOne(change) : FormatOfGroup(change);
    }

    private static string FormatOfGroup(TestChangeRequest change)
    {
        return $$"""
            Rules:
            {{string.Join('\n', change.Constraints.Select(x => $"- {x}"))}}

            Return one JSON object, wrapped in ```json fences, and nothing else:

            {
              "usingsToAdd": ["Fully.Qualified.Namespace"],
              "helperMethodsToAdd": ["private static ReturnType HelperName(...) { ... }"],
              "tests": ["[TestAttribute]\npublic void TestName() { ... }"],
              "integrationRationale": "One sentence that says what you changed and why."
            }

            - tests: every test of the group as it should be, each complete and with its attributes. Repeat one that stays as it
              is. One that you leave out is removed from the test file.
            - helperMethodsToAdd: members that the test class doesn't have yet, each complete. Tests don't go here.
            - usingsToAdd: namespaces that the file doesn't have yet, without "using" and the semicolon. Leave it empty when
              none is needed.
            """;
    }

    private static string FormatOfOne(TestChangeRequest change)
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
