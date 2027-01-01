using System.CommandLine;
using TestMap.Models.Configuration;
using TestMap.Services.Experiment.Reporting;
using TestMap.Services.Export;

namespace TestMap.CLIOptions;

/// <summary>The <c>export</c> command. Its only part so far writes a study as plain tables, see <see cref="TableExport"/>.</summary>
public static class ExportCommand
{
    /// <param name="loadConfig">Reads the config at a path, or the default one for an empty path.</param>
    public static Command Create(Func<string, TestMapConfig> loadConfig)
    {
        var config = new Option<string>("--config", "-c") { Description = "The config of the study. It says where the databases and results are." };
        var target = new Option<string>("--output", "-o") { Description = "The folder to write. It must not exist yet.", Required = true };
        var unfinished = new Option<bool>("--unfinished")
        {
            Description = "Also when a run is still going or was stopped. What is there so far is exported."
        };
        var tables = new Command(
            "tables", "Write a study as plain tables, to calculate with it. They hold other people's code: don't publish them.");
        tables.Options.Add(config);
        tables.Options.Add(target);
        tables.Options.Add(unfinished);
        tables.SetAction(async result =>
        {
            try
            {
                var study = loadConfig(result.GetValue(config) ?? string.Empty);
                var output = study.RuntimeConfig.FilePaths.OutputDirPath;
                if (string.IsNullOrWhiteSpace(output))
                    throw new InvalidOperationException("The config has no RuntimeConfig.FilePaths.OutputDirPath.");

                var folder = result.GetValue(target)!;
                var written = await TableExport.WriteAsync(new TableExportRequest(
                    output, ExperimentResultsWriter.ResolveResultsFilePath(study.ExperimentConfig), folder,
                    result.GetValue(unfinished)));
                Console.WriteLine(
                    $"Wrote {written.Rows:N0} rows of {written.Repositories} repositories to {Path.GetFullPath(folder)}" +
                    (written.HasResults ? "." : ", without results: there is no results file."));
                foreach (var missing in written.MissingFiles)
                    Console.Error.WriteLine($"Not exported, because it isn't there any more: {missing}");
                return 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Console.Error.WriteLine($"export tables failed: {exception.Message}");
                return 1;
            }
        });

        return new Command("export", "Write a finished study to files.") { tables };
    }
}
