using System.CommandLine;
using TestMap.Experiments.RedundantTests;
using TestMap.Models.Configuration;

namespace TestMap.CLIOptions;

/// <summary>The <c>redundant-tests</c> command, see <see cref="RedundantTestReport"/>.</summary>
public static class RedundantTestsCommand
{
    /// <param name="loadConfig">Reads the config at a path, or the default one for an empty path.</param>
    public static Command Create(Func<string, TestMapConfig> loadConfig)
    {
        var config = new Option<string>("--config", "-c") { Description = "The config of the study. It says where the databases are." };
        var target = new Option<string>("--output", "-o") { Description = "The CSV file to write. It must not exist yet.", Required = true };
        var command = new Command(
            "redundant-tests",
            "List the tests that do nothing to the mutants that the others don't do, from what collect-tests and experiment saved.");
        command.Options.Add(config);
        command.Options.Add(target);
        command.SetAction(async result =>
        {
            try
            {
                var paths = loadConfig(result.GetValue(config) ?? string.Empty).RuntimeConfig.FilePaths;
                if (string.IsNullOrWhiteSpace(paths.OutputDirPath))
                    throw new InvalidOperationException("The config has no RuntimeConfig.FilePaths.OutputDirPath.");

                var file = result.GetValue(target)!;
                var found = await RedundantTestReport.WriteAsync(paths, file);
                Console.WriteLine(
                    $"Judged {found.Judged:N0} of {found.Tests:N0} tests of {found.Repositories} repositories: " +
                    $"{found.Redundant:N0} possibly redundant, and {found.CanGo:N0} of them can go together.");
                if (found.Generated > 0)
                    Console.WriteLine(
                        $"Judged {found.Generated:N0} generated tests: {found.Repeating:N0} repeat what the repository's tests do.");
                Console.WriteLine($"Wrote {Path.GetFullPath(file)}");
                foreach (var repository in found.WithoutFlakyTests)
                    Console.Error.WriteLine($"Nobody knows which tests are flaky, because there is no saved image: {repository}");
                return 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Console.Error.WriteLine($"redundant-tests failed: {exception.Message}");
                return 1;
            }
        });
        return command;
    }
}
