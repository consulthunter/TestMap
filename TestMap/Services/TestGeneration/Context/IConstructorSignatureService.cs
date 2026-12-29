using Microsoft.CodeAnalysis;

namespace TestMap.Services.TestGeneration.Context;

public interface IConstructorSignatureService
{
    /// <summary>
    /// Lists how the types that a test of the method needs can be created: the method's own type, the types of its
    /// parameters, and the types that the constructors of its own type take. Only the repository's own types are
    /// listed, each with its signatures as the compiler knows them.
    /// </summary>
    /// <param name="document">The method's file in a loaded project, or null when the project didn't load. Then the
    /// constructors are read from <paramref name="containingTypeSource"/>.</param>
    /// <param name="methodName">Name of the method</param>
    /// <param name="startLine">First line of the method in the file, counted from 0</param>
    /// <param name="endLine">Last line of the method in the file, counted from 0</param>
    /// <param name="methodSource">Source text of the method</param>
    /// <param name="containingTypeSource">Source text of the type that holds the method</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<string> DescribeAsync(
        Document? document,
        string methodName,
        int startLine,
        int endLine,
        string methodSource,
        string containingTypeSource,
        CancellationToken cancellationToken = default);
}
