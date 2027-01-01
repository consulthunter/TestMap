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

    /// <summary>
    /// Saves the calls that one analysis found. The calls that the same members already have are loaded with one
    /// query and compared in memory, and everything that is new is saved in one transaction.
    /// </summary>
    /// <remarks>
    /// A call is the same one when the calling member, the called member and its position are the same. Chained calls
    /// start at the same place, so the position has the end too. A call that is already there keeps its row and how
    /// sure it was, and gets the new text, also when it comes twice in <paramref name="models"/>.
    /// </remarks>
    /// <param name="models">The calls.</param>
    /// <param name="origin">
    /// Who the analysis is for. Of an attempt, only the calls in members that it added or changed are saved. A member
    /// that it left alone has its calls already, on the lines that they have in the repository.
    /// </param>
    public async Task SaveAllAsync(IReadOnlyCollection<InvocationModel> models, MemberAnalysisOrigin? origin = null)
    {
        if (origin is { IsBaseline: false } && models.Count > 0)
        {
            var own = (await _context.Members.OfOrigin(origin).Select(x => x.Id).ToListAsync()).ToHashSet();
            models = models.Where(x => own.Contains(x.MemberId)).ToList();
        }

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
                if (known.TryGetValue(key, out var same))
                {
                    if (same.FullString == model.FullString) continue;
                    same.FullString = model.FullString;
                    same.ContentHash = model.ContentHash;
                    continue;
                }

                var row = model.ToEntity();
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

    private readonly record struct CallKey(
        int MemberId, int? InvokedMemberId, int StartLine, int Start, int EndLine, int End)
    {
        public static CallKey Of(InvocationEntity row)
        {
            return new CallKey(row.MemberId, row.InvokedMemberId, row.Location.StartLineNumber,
                row.Location.BodyStartPosition, row.Location.EndLineNumber, row.Location.BodyEndPosition);
        }

        public static CallKey Of(InvocationModel model)
        {
            return new CallKey(model.MemberId, model.InvokedMemberId, model.Location.StartLineNumber,
                model.Location.BodyStartPosition, model.Location.EndLineNumber, model.Location.BodyEndPosition);
        }
    }
}
