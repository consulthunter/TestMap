using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Rules;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace TestMap.Services.Experiment.Execution;

/// <param name="Label">The name of the list and its file, as it is saved with the run.</param>
/// <param name="Sha256">The checksum of the file.</param>
public sealed record SavedCandidateList(string Label, string Sha256, CandidateList List);

/// <summary>
/// Saved lists of methods. A list is a folder with one file for each repository, so that repositories that run at the
/// same time don't write the same file, and the checksum of a file never changes once it is written.
/// </summary>
public sealed class CandidateListService(TestMapDbContext dbContext, TestMapConfig rootConfig)
{
    public const string DefaultFolderName = "candidate-lists";

    private const int SchemaVersion = 1;

    private const string Header =
        "# A saved list of methods. TestMap writes it once and doesn't change it: see \"Candidate Cohorts\" in Docs/CONFIG.md.\n";

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .DisableAliases()
        .WithNewLine("\n")
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    public static void PrepareConfiguration(ExperimentConfig config)
    {
        // The seed is fixed, not drawn for each run, so that a resumed run, both lanes and later studies choose the same
        // methods. It is saved with the run. A run that uses a list takes the order of the list instead.
        if (config.CandidateCohort.Mode != CandidateCohortMode.Reuse &&
            config.CandidateCohort.Randomize &&
            !config.CandidateCohort.RandomSeed.HasValue)
            config.CandidateCohort.RandomSeed = CandidateCohortConfig.DefaultRandomSeed;

        if (config.CandidateCohort.Mode != CandidateCohortMode.Disabled &&
            string.IsNullOrWhiteSpace(config.ExperimentSeriesId))
            config.ExperimentSeriesId = config.CandidateCohort.Id?.Trim();
    }

    /// <summary>Stops a run that would find the file in its way only after it measured its baseline.</summary>
    public void RequireNoList(ExperimentConfig config, string repository, string commit)
    {
        var path = PathOf(config, repository, commit);
        if (File.Exists(path)) throw AlreadyThere(config, path);
    }

    public async Task<SavedCandidateList> CreateAsync(
        ExperimentConfig config, string repository, string commit, IReadOnlyList<CandidateMethod> methods,
        CancellationToken cancellationToken = default)
    {
        var name = NameOf(config);
        if (methods.Count == 0)
            throw new InvalidOperationException(
                $"The list '{name}' can't be saved, because no method was chosen.");
        if (methods.FirstOrDefault(x => x.TargetKind is TaskTargetKind.TestGroup or TaskTargetKind.Bug) is { } other)
            throw new InvalidOperationException(
                $"The list '{name}' can't have '{other.TargetName}'. A list holds methods and tests.");
        if (methods.FirstOrDefault(x => x.TargetKind == TaskTargetKind.Method && !x.ExistingTestMemberId.HasValue) is { } without)
            throw new InvalidOperationException(
                $"The list '{name}' can't have '{without.MethodName}', because it has no link to a test. " +
                "An experiment needs one to compare with.");

        var list = new CandidateList
        {
            SchemaVersion = SchemaVersion,
            Name = name,
            Repository = repository,
            Commit = commit,
            SavedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Selection = SelectionOf(config),
            Methods = await DescribeAsync(methods, cancellationToken)
        };
        var path = PathOf(config, repository, commit);
        var content = Encoding.UTF8.GetBytes(Header + Serializer.Serialize(list));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var unfinished = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(unfinished, content, cancellationToken);
            File.Move(unfinished, path, false);
        }
        catch (IOException) when (File.Exists(path))
        {
            throw AlreadyThere(config, path);
        }
        finally
        {
            File.Delete(unfinished);
        }

        return new SavedCandidateList(LabelOf(name, path), Sha256(content), list);
    }

    /// <summary>Reads the list for this repository and commit, and checks that it was made for a run like this one.</summary>
    public async Task<SavedCandidateList> ReadAsync(
        ExperimentConfig config, string repository, string commit, CancellationToken cancellationToken = default)
    {
        var name = NameOf(config);
        var path = PathOf(config, repository, commit);
        if (!File.Exists(path))
            throw new InvalidOperationException(
                $"The list '{name}' has no file for {repository} at {commit}. It should be {path}. Copy it there, or " +
                "run once with CandidateCohort.Mode 'create'.");

        var content = await File.ReadAllBytesAsync(path, cancellationToken);
        var list = Parse(content, path);
        var asked = SelectionOf(config);
        string[] differences =
        [
            .. Difference("the repository", list.Repository, repository, StringComparison.OrdinalIgnoreCase),
            .. Difference("the commit", list.Commit, commit, StringComparison.OrdinalIgnoreCase),
            .. Difference("Objective", list.Selection.Objective, asked.Objective),
            .. Difference("CandidateSelectionStrategy", list.Selection.Strategy, asked.Strategy),
            .. Difference("CandidateLimit", list.Selection.CandidateLimit, asked.CandidateLimit),
            .. Difference("MinCoverageThreshold", list.Selection.MinCoverage, asked.MinCoverage),
            .. Difference("MaxCoverageThreshold", list.Selection.MaxCoverage, asked.MaxCoverage)
        ];
        if (differences.Length > 0)
            throw new InvalidOperationException(
                $"The list '{name}' was made for another kind of run: {string.Join("; ", differences)}. Use the same " +
                "settings, or make a new list.");

        return new SavedCandidateList(LabelOf(name, path), Sha256(content), list);
    }

    private static CandidateList Parse(byte[] content, string path)
    {
        CandidateList? list;
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8);
            list = Deserializer.Deserialize<CandidateList?>(reader);
        }
        catch (YamlException ex)
        {
            throw new InvalidDataException($"The list of methods {path} can't be read: {ex.Message}", ex);
        }

        if (list == null) throw new InvalidDataException($"The list of methods {path} is empty.");
        if (list.SchemaVersion != SchemaVersion)
            throw new InvalidDataException(
                $"The list of methods {path} has version {list.SchemaVersion}, and this TestMap reads version {SchemaVersion}.");
        if (list.Selection == null || list.Methods is not { Count: > 0 } ||
            list.Methods.Any(x => string.IsNullOrWhiteSpace(x?.Path) || string.IsNullOrWhiteSpace(x.Id)))
            throw new InvalidDataException(
                $"The list of methods {path} needs a selection, and methods that each have a path and an id.");
        if (list.Methods.GroupBy(x => (x.Path, x.Id)).FirstOrDefault(x => x.Count() > 1) is { } twice)
            throw new InvalidDataException($"The list of methods {path} has {twice.Key.Id} twice.");
        return list;
    }

    private CandidateListSelection SelectionOf(ExperimentConfig config)
    {
        return new CandidateListSelection
        {
            Objective = config.Objective,
            Strategy = (config.CandidateSelectionStrategy ??
                        rootConfig.TestingConfig.GenerationConfig.TargetSelection.Strategy ??
                        TargetSelectionStrategy.Existing).ToString(),
            CandidateLimit = config.CandidateLimit,
            MinCoverage = config.CoverageRange().Min,
            MaxCoverage = config.CoverageRange().Max,
            RandomSeed = config.CandidateCohort.Randomize ? config.CandidateCohort.RandomSeed : null,
            Rules = RuleVersions.Selection
        };
    }

    private async Task<List<ListedMethod>> DescribeAsync(
        IReadOnlyList<CandidateMethod> methods, CancellationToken cancellationToken)
    {
        var ids = methods.Select(x => x.MemberId).ToList();
        var known = await ListedMethods.LoadAsync(dbContext, ids, cancellationToken);
        return methods
            .Select(x => known.TryGetValue(x.MemberId, out var method) && method.Id.Length > 0
                ? method
                : throw new InvalidOperationException(
                    $"'{x.MethodName}' can't be in a list, because the compiler gave it no id."))
            .ToList();
    }

    private string PathOf(ExperimentConfig config, string repository, string commit)
    {
        var folder = string.IsNullOrWhiteSpace(config.CandidateCohort.Folder)
            ? Path.Combine(
                rootConfig.RuntimeConfig.FilePaths.OutputDirPath ?? string.Empty, DefaultFolderName, NameOf(config))
            : config.CandidateCohort.Folder;
        var name = new string(repository.Select(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '.' ? x : '_').ToArray());
        return Path.GetFullPath(Path.Combine(folder, $"{name.ToLowerInvariant()}@{commit.ToLowerInvariant()}.yaml"));
    }

    private static string NameOf(ExperimentConfig config)
    {
        return string.IsNullOrWhiteSpace(config.CandidateCohort.Id)
            ? throw new InvalidOperationException("ExperimentConfig.CandidateCohort.Id is required.")
            : config.CandidateCohort.Id.Trim();
    }

    private static string LabelOf(string name, string path)
    {
        return $"{name}/{Path.GetFileName(path)}";
    }

    private static string Sha256(byte[] content)
    {
        return Convert.ToHexStringLower(SHA256.HashData(content));
    }

    private static InvalidOperationException AlreadyThere(ExperimentConfig config, string path)
    {
        return new InvalidOperationException(
            $"The list '{NameOf(config)}' already has a file for this repository and commit: {path}. Use " +
            "CandidateCohort.Mode 'reuse' to work on its methods, or choose another CandidateCohort.Id.");
    }

    private static IEnumerable<string> Difference(
        string what, string list, string run, StringComparison comparison = StringComparison.Ordinal)
    {
        return string.Equals(list, run, comparison) ? [] : [$"{what} is '{list}' in the list and '{run}' in this run"];
    }

    private static IEnumerable<string> Difference<T>(string what, T list, T run) where T : IFormattable
    {
        return Equals(list, run) ? [] : [FormattableString.Invariant($"{what} is {list} in the list and {run} in this run")];
    }
}
