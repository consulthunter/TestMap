using System.Formats.Tar;
using System.Text;

namespace TestMap.Services.TestExecution.Plan;

/// <summary>The script and the plan beside it, which every container gets when it starts.</summary>
public static class RunnerFiles
{
    public const string Script = "run.py";
    public const string LinuxParent = "/app";
    public const string LinuxFolder = $"{LinuxParent}/testmap";
    public const string WindowsFolder = @"C:\app\testmap";

    /// <summary>From <c>TestMap/Docker/runner</c>. It is built into TestMap, so the two always fit together.</summary>
    public static string ReadScript()
    {
        using var stream = typeof(RunnerFiles).Assembly.GetManifestResourceStream(Script) ??
                           throw new InvalidOperationException($"{Script} isn't built into TestMap.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Both as an archive that <c>docker cp</c> unpacks in <see cref="LinuxParent"/>.</summary>
    public static Stream Archive(RunPlan plan)
    {
        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Gnu, true))
        {
            var folder = LinuxFolder[(LinuxFolder.LastIndexOf('/') + 1)..];
            writer.WriteEntry(new GnuTarEntry(TarEntryType.Directory, folder + "/"));
            foreach (var (name, text) in new[] { (Script, ReadScript()), (RunPlan.FileName, plan.ToJson()) })
                writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, $"{folder}/{name}")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text))
                });
        }

        archive.Position = 0;
        return archive;
    }

    /// <summary>Both as files in a folder, for a container that has it mounted.</summary>
    public static async Task WriteAsync(string directory, RunPlan plan)
    {
        await SavePlanAsync(directory, plan);
        await File.WriteAllTextAsync(Path.Combine(directory, Script), ReadScript());
    }

    public static async Task SavePlanAsync(string directory, RunPlan plan)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, RunPlan.FileName), plan.ToJson());
    }

    /// <summary>Beside the plan. The same step can run more than once, as in the check of an image.</summary>
    public static async Task SaveRecordAsync(string directory, string step, string json)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, StepRecord.FileName(step));
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(directory, StepRecord.FileName($"{step}-run{i}"));
        await File.WriteAllTextAsync(path, json);
    }
}
