namespace TestMap.Services.TestExecution.Images;

/// <summary>The <c>docker</c> program. Each argument is passed on by itself, so none can turn into two.</summary>
public interface IDockerCli
{
    /// <summary>Starts Docker or switches its system when needed, and throws when it doesn't answer.</summary>
    Task EnsureDockerContextReadyAsync(string context);

    /// <param name="output">Gets the output byte by byte, for a tar file. Otherwise it is in the result.</param>
    /// <param name="input">What the program reads, for a tar file that goes into a container.</param>
    Task<ProcessExecutionResult> RunDockerAsync(
        IReadOnlyList<string> arguments, Stream? output = null, Stream? input = null);
}
