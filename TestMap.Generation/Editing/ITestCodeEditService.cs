

namespace TestMap.Generation.Editing;

public interface ITestCodeEditService
{
    bool EnsureTestClassExists(CandidateMethodContext context);

    bool AppendTestMethod(CandidateMethodContext context, string testMethodCode);

    TestMethodAppendResult AppendTestMethodWithResult(CandidateMethodContext context, string testMethodCode);

    bool ReplaceTestMethod(CandidateMethodContext context, string existingMethodName, string replacementTestMethodCode);
}
