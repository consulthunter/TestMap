using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Rules;

namespace TestMap.Persistence.Ef.Repositories.Testing;

public class EnvironmentRecordRepository
{
    private readonly TestMapDbContext _context;

    public EnvironmentRecordRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>Saves the answers for a repository in place of the ones from an earlier run.</summary>
    public async Task ReplaceAsync(
        int projectId,
        RepositoryEnvironment environment,
        CancellationToken cancellationToken = default)
    {
        var earlier = await _context.EnvironmentRecords
            .Where(x => x.ProjectId == projectId)
            .ToDictionaryAsync(x => x.Question, cancellationToken);

        foreach (var answer in environment.Answers)
        {
            if (!earlier.Remove(answer.Question, out var entity))
            {
                entity = new EnvironmentRecordEntity { ProjectId = projectId, Question = answer.Question };
                _context.EnvironmentRecords.Add(entity);
            }

            entity.Value = answer.Value;
            entity.Source = answer.Source;
            entity.File = answer.File;
            entity.Line = answer.Line;
            entity.Reason = answer.Reason;
            entity.RulesVersion = RuleVersions.Environment;
        }

        _context.EnvironmentRecords.RemoveRange(earlier.Values);
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The answers for a repository, by question. Empty before its first baseline run.</summary>
    public async Task<IReadOnlyDictionary<string, EnvironmentAnswer>> GetAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        return await _context.EnvironmentRecords
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .ToDictionaryAsync(
                x => x.Question,
                x => new EnvironmentAnswer(x.Question, x.Value, x.Source, x.File, x.Line, x.Reason),
                cancellationToken);
    }
}
