using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class InvocationRepository
{
    private readonly TestMapDbContext _context;

    public InvocationRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<List<InvocationModel>> GetAllAsync()
    {
        var entities = await _context.Invocations.ToListAsync();
        return entities.Select(x => x.ToDomain()).ToList();
    }

    public async Task<InvocationModel?> GetByIdAsync(int id)
    {
        var entity = await _context.Invocations.FindAsync(id);
        return entity?.ToDomain();
    }

    public async Task<InvocationModel?> GetByContentHashAsync(string contenHash)
    {
        var entity = await _context.Invocations.FirstOrDefaultAsync(x => x.ContentHash == contenHash);
        return entity?.ToDomain();
    }

    /// <summary>
    /// Saves the calls that one analysis found. The calls that the same members already have are loaded with one
    /// query and compared in memory, and everything that is new or changed is saved in one transaction.
    /// </summary>
    /// <remarks>
    /// A call is the same one when the calling member, the called member, its text and where it starts are the same.
    /// All of those are part of the content hash, so there is no need to look for the hash too. A call that is
    /// already there keeps its row, also when it comes twice in <paramref name="models"/>.
    /// </remarks>
    public async Task SaveAllAsync(IReadOnlyCollection<InvocationModel> models)
    {
        if (models.Count == 0) return;

        // One parameter for all of them: a project can have more members than SQLite takes parameters.
        var memberIds = models.Select(x => x.MemberId).Distinct().ToList();
        var rows = await _context.Invocations
            .Where(x => EF.Parameter(memberIds).Contains(x.MemberId))
            .OrderBy(x => x.Id)
            .ToListAsync();
        try
        {
            var known = new Dictionary<CallKey, InvocationEntity>();
            foreach (var row in rows) known.TryAdd(CallKey.Of(row), row);

            foreach (var model in models)
            {
                var key = CallKey.Of(model);
                if (known.TryGetValue(key, out var row))
                {
                    Update(row, model);
                    continue;
                }

                row = model.ToEntity();
                known.Add(key, row);
                rows.Add(row);
                _context.Invocations.Add(row);
            }

            await _context.SaveChangesAsync();
        }
        finally
        {
            // Otherwise every later save of this context compares all of them again.
            foreach (var row in rows) _context.Entry(row).State = EntityState.Detached;
        }
    }

    private static void Update(InvocationEntity row, InvocationModel model)
    {
        row.ContentHash = model.ContentHash;
        row.IsAssertion = model.IsAssertion;
        row.ResolutionStatus = model.ResolutionStatus;
        row.TargetSymbol = model.TargetSymbol;
        row.SyntaxKind = model.SyntaxKind;
        row.CallerMemberSymbol = model.CallerMemberSymbol;
        row.CallerFilePath = model.CallerFilePath;
    }

    private readonly record struct CallKey(
        int MemberId, int? InvokedMemberId, string FullString, int StartLineNumber, int BodyStartPosition)
    {
        public static CallKey Of(InvocationEntity row)
        {
            return new CallKey(row.MemberId, row.InvokedMemberId, row.FullString,
                row.Location.StartLineNumber, row.Location.BodyStartPosition);
        }

        public static CallKey Of(InvocationModel model)
        {
            return new CallKey(model.MemberId, model.InvokedMemberId, model.FullString,
                model.Location.StartLineNumber, model.Location.BodyStartPosition);
        }
    }
}
