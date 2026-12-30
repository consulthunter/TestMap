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
        RepositoryEnvironment environment,
        CancellationToken cancellationToken = default)
    {
        var earlier = await _context.EnvironmentRecords
            .ToDictionaryAsync(x => x.Question, cancellationToken);

        foreach (var answer in environment.Answers)
        {
            earlier.Remove(answer.Question, out var entity);
            Write(answer, entity);
        }

        _context.EnvironmentRecords.RemoveRange(earlier.Values);
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Saves more answers and leaves the others as they are.</summary>
    public async Task AddAsync(
        IReadOnlyCollection<EnvironmentAnswer> answers,
        CancellationToken cancellationToken = default)
    {
        foreach (var answer in answers)
            Write(answer, await _context.EnvironmentRecords.SingleOrDefaultAsync(
                x => x.Question == answer.Question, cancellationToken));
        await _context.SaveChangesAsync(cancellationToken);
    }

    private void Write(EnvironmentAnswer answer, EnvironmentRecordEntity? entity)
    {
        if (entity == null)
        {
            entity = new EnvironmentRecordEntity { Question = answer.Question };
            _context.EnvironmentRecords.Add(entity);
        }

        entity.Value = answer.Value;
        entity.Source = answer.Source;
        entity.File = answer.File;
        entity.Line = answer.Line;
        entity.Reason = answer.Reason;
        entity.RulesVersion = RuleVersions.Environment;
    }

    /// <summary>The answers for a repository, by question. Empty before its first baseline run.</summary>
    public async Task<IReadOnlyDictionary<string, EnvironmentAnswer>> GetAsync(
        CancellationToken cancellationToken = default)
    {
        return await _context.EnvironmentRecords
            .AsNoTracking()
            .ToDictionaryAsync(
                x => x.Question,
                x => new EnvironmentAnswer(x.Question, x.Value, x.Source, x.File, x.Line, x.Reason),
                cancellationToken);
    }
}
