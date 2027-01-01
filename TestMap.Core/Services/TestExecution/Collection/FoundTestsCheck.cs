using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>
/// Compares the tests that the code analysis found with the results of the repository's own tests, and saves what only one
/// side has. The decision is <see cref="FoundTestRules.Compare"/>.
/// </summary>
public sealed class FoundTestsCheck(
    ProjectContext context, TestMapDbContext database, EnvironmentRecordRepository environmentRecords)
{
    /// <summary>The rows of an earlier run go, also when this one gave no results.</summary>
    public async Task SaveAsync(int testRunId, CancellationToken cancellationToken = default)
    {
        var ran = ReadResults();
        var projects = await TestAssemblies.LoadAsync(database, cancellationToken);
        var comparison = ran.Count == 0 ? null : FoundTestRules.Compare(ran, await ReadClassesAsync(cancellationToken));

        database.TestDetectionDifferences.RemoveRange(
            await database.TestDetectionDifferences.ToListAsync(cancellationToken));
        database.TestDetectionDifferences.AddRange((comparison?.Differences ?? []).Select(x =>
            new TestDetectionDifferenceEntity
            {
                TestRunId = testRunId,
                Kind = x.Kind,
                Test = x.Test,
                TestProjectId = projects.Find(x.ProjectPath),
                TestAssembly = TestAssemblies.NameOf(x.ProjectPath),
                MemberId = x.MemberId,
                Reason = x.Reason
            }));
        await environmentRecords.AddAsync(
            [
                new EnvironmentAnswer(
                    FoundTestRules.RuleId,
                    comparison?.Summary ?? string.Empty,
                    EnvironmentSources.Default,
                    string.Empty,
                    null,
                    comparison == null
                        ? "The run gave no test results to compare with."
                        : "The tests that TestMap found, against the results of the repository's own tests.")
            ],
            cancellationToken);

        if (comparison is not { Differences.Count: > 0 }) return;
        context.Project.Logger?.Warning(
            "Found tests: {Summary}. The table test_detection_differences lists them.", comparison.Summary);
    }

    private IReadOnlyList<FoundTest> ReadResults()
    {
        var folder = Path.Combine(context.Project.DirectoryPath, PlanWriter.CoverageFolder);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.trx").SelectMany(ContainerResults.ReadTests).ToList()
            : [];
    }

    private async Task<IReadOnlyList<AnalyzedClass>> ReadClassesAsync(CancellationToken cancellationToken)
    {
        var classes = await (
                from type in database.Objects.AsNoTracking()
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                join project in database.CSharpProjects.AsNoTracking() on file.CSharpProjectId equals project.Id
                where type.Kind == "class" || type.Kind == "record"
                select new { type.Id, type.Signature, type.Namespace, type.Name, type.Modifiers, type.FullString, project.FilePath, project.BuildMetadata, project.IsTestProject })
            .ToListAsync(cancellationToken);
        var methods = (await (
                    from member in database.Members.AsNoTracking()
                    where member.Kind == "method" && member.OriginKind == MemberOrigin.Baseline
                    select new { member.ObjectEntityId, member.Id, member.Name, member.IsTestMember })
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.ObjectEntityId, x => new AnalyzedMethod(x.Id, x.Name, x.IsTestMember));

        return classes
            .Select(x => new AnalyzedClass(
                TypeId.FullName(x.Signature, x.Namespace, x.Name),
                x.Name,
                x.Modifiers.Contains("abstract"),
                ReadBases(x.FullString),
                x.FilePath,
                x.IsTestProject,
                x.BuildMetadata.BuildTargets,
                methods[x.Id].ToList()))
            .ToList();
    }

    /// <summary>The database has the text of a class and not its base types, so they are read from there.</summary>
    internal static IReadOnlyList<string> ReadBases(string declaration)
    {
        // Only the head counts, and parsing whole classes would take long in a large repository.
        var body = declaration.IndexOf('{');
        var head = body < 0 ? declaration : declaration[..body] + "{}";
        if (!head.Contains(':')) return [];

        return SyntaxFactory.ParseMemberDeclaration(head) is BaseTypeDeclarationSyntax { BaseList.Types: var types }
            ? types.Select(x => NameOf(x.Type)).OfType<string>().ToList()
            : [];
    }

    private static string? NameOf(TypeSyntax type)
    {
        return type switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null
        };
    }
}
