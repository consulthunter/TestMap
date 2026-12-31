using System.CommandLine;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;

namespace TestMap.CLIOptions;

/// <summary>The <c>images</c> command and its parts. The work is in <see cref="SavedImageCommands"/>.</summary>
public static class ImagesCommand
{
    /// <param name="loadConfig">Reads the config at a path, or the default one for an empty path.</param>
    /// <param name="createDocker">For tests. Without it, the Docker of this machine.</param>
    public static Command Create(Func<string, TestMapConfig> loadConfig, Func<IDockerCli>? createDocker = null)
    {
        var images = new Command("images", "Show, remove, export and import the saved images of repositories, with what was collected in them.");

        images.Subcommands.Add(CreatePart("list", "Show the saved images and databases.", [], (commands, _) => Done(commands.ListAsync())));

        var pruneRepository = new Option<string>("--repository", "-r") { Description = "Every image of this repository, as owner/name." };
        var all = new Option<bool>("--all") { Description = "Every image of a repository that has a name of TestMap's." };
        var yes = new Option<bool>("--yes") { Description = "Remove them. Without it, the command only shows them." };
        images.Subcommands.Add(CreatePart(
            "prune",
            "Remove images and databases that nothing uses any more, or the ones you choose.",
            [pruneRepository, all, yes],
            (commands, result) => commands.PruneAsync(
                result.GetValue(pruneRepository), result.GetValue(all), result.GetValue(yes))));

        var repository = new Option<string>("--repository", "-r") { Description = "The repository, as owner/name.", Required = true };
        var commit = new Option<string>("--commit") { Description = "The start of the commit, when several images fit." };
        var fingerprint = new Option<string>("--fingerprint")
        {
            Description = "The start of the fingerprint, when one commit has several images. `images list` shows it."
        };
        var target = new Option<string>("--output", "-o") { Description = "The file to write.", Required = true };
        images.Subcommands.Add(CreatePart(
            "export",
            "Write a saved image and its databases to files, for another machine or an archive. They hold other people's code: don't publish them.",
            [repository, commit, fingerprint, target],
            (commands, result) => Done(commands.ExportAsync(
                result.GetValue(repository)!, result.GetValue(commit), result.GetValue(fingerprint), result.GetValue(target)!))));

        var source = new Option<string>("--input", "-i") { Description = "A file that `images export` wrote.", Required = true };
        images.Subcommands.Add(CreatePart(
            "import",
            "Load an exported image with its databases, and add them to the list.",
            [source],
            (commands, result) => Done(commands.ImportAsync(result.GetValue(source)!))));
        return images;

        Command CreatePart(
            string name, string description, Option[] options, Func<SavedImageCommands, ParseResult, Task<bool>> run)
        {
            var config = new Option<string>("--config", "-c")
            {
                Description = "Config file path. It says which Docker context to use and where the targets are."
            };
            var command = new Command(name, description);
            command.Options.Add(config);
            foreach (var option in options) command.Options.Add(option);
            command.SetAction(async result =>
            {
                try
                {
                    var runtime = loadConfig(result.GetValue(config) ?? string.Empty).RuntimeConfig;
                    var docker = createDocker?.Invoke() ??
                                 new DockerCommandRunner(new ProjectContext(new ProjectModel()), new DockerRuntimePathMapper());
                    var commands = new SavedImageCommands(
                        docker, runtime.Docker.DefaultContext, SavedImageList.For(runtime.FilePaths),
                        CollectedDatabaseFolder.For(runtime.FilePaths), Console.Out);
                    return await run(commands, result) ? 0 : 1;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Console.Error.WriteLine($"images {name} failed: {exception.Message}");
                    return 1;
                }
            });
            return command;
        }
    }

    private static async Task<bool> Done(Task task)
    {
        await task;
        return true;
    }
}
