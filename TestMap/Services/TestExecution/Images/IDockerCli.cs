namespace TestMap.Services.TestExecution.Images;

/// <summary>The <c>docker</c> program. Each argument is passed on by itself, so none can turn into two.</summary>
public interface IDockerCli
{
    /// <param name="output">Gets the output byte by byte, for a tar file. Otherwise it is in the result.</param>
    Task<ProcessExecutionResult> RunDockerAsync(IReadOnlyList<string> arguments, Stream? output = null);
}
