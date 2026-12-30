using Microsoft.EntityFrameworkCore;
using TestMap.Models.Coverage;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Mappings;
using TestMap.Persistence.Ef.Repositories.Code;

namespace TestMap.Persistence.Ef.Repositories.Coverage;

public class CoverageReportRepository
{
    private readonly TestMapDbContext _context;

    public CoverageReportRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<int> InsertOrUpdateAsync(CoverageReportModel model)
    {
        var existing = await FindExistingAsync(model);

        return await InsertOrUpdateAsync(model, existing);
    }

    public async Task<int> InsertOrUpdateAsync(
        CoverageReportModel model,
        CoverageReportEntity? existing)
    {
        existing ??= await FindExistingAsync(model);
        var sourceProjectId = await _context.FindProjectIdAsync(model.SourceProjectPath);
        var testProjectId = await _context.FindProjectIdAsync(model.TestProjectPath);

        if (existing != null)
        {
            if (HasChanged(existing, model, sourceProjectId, testProjectId))
            {
                existing.LineRate = SanitizeDouble(model.LineRate);
                existing.BranchRate = SanitizeDouble(model.BranchRate);
                existing.Complexity = SanitizeDouble(model.ComplexityValue);
                existing.Version = model.Version;
                existing.RunId = model.RunId;
                existing.CollectionStatus = model.CollectionStatus;
                existing.CollectionReason = model.CollectionReason;
                existing.SuccessfulCollector = model.SuccessfulCollector;
                existing.CollectionMetadataJson = model.CollectionMetadataJson;
                existing.HasUsableCoverage = model.HasUsableCoverage;
                existing.LineCountsAvailable = model.LineCountsAvailable;
                existing.BranchCountsAvailable = model.BranchCountsAvailable;
                existing.MeasurementPolicyVersion = model.MeasurementPolicyVersion;
                existing.RawObjectCount = model.RawObjectCount;
                existing.MappedObjectCount = model.MappedObjectCount;
                existing.RawMemberCount = model.RawMemberCount;
                existing.MappedMemberCount = model.MappedMemberCount;
                existing.LinesCovered = model.LinesCovered;
                existing.LinesValid = model.LinesValid;
                existing.BranchesCovered = model.BranchesCovered;
                existing.BranchesValid = model.BranchesValid;
                existing.ScopeKind = model.ScopeKind;
                existing.ReportRole = model.ReportRole;
                existing.ExperimentRunId = model.ExperimentRunId;
                existing.SourceProjectId = sourceProjectId;
                existing.TestProjectId = testProjectId;
                existing.TargetFramework = model.TargetFramework;
                await _context.SaveChangesAsync();
            }

            return existing.Id;
        }

        var entity = model.ToEntity(sourceProjectId, testProjectId);
        _context.CoverageReports.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }

    private static bool HasChanged(
        CoverageReportEntity entity, CoverageReportModel model, int? sourceProjectId, int? testProjectId)
    {
        return entity.LineRate != SanitizeDouble(model.LineRate) ||
               entity.BranchRate != SanitizeDouble(model.BranchRate) ||
               entity.Complexity != SanitizeDouble(model.ComplexityValue) ||
               entity.Version != model.Version ||
               entity.RunId != model.RunId ||
               entity.CollectionStatus != model.CollectionStatus ||
               entity.CollectionReason != model.CollectionReason ||
               entity.SuccessfulCollector != model.SuccessfulCollector ||
               entity.CollectionMetadataJson != model.CollectionMetadataJson ||
               entity.HasUsableCoverage != model.HasUsableCoverage ||
               entity.LineCountsAvailable != model.LineCountsAvailable ||
               entity.BranchCountsAvailable != model.BranchCountsAvailable ||
               entity.MeasurementPolicyVersion != model.MeasurementPolicyVersion ||
               entity.RawObjectCount != model.RawObjectCount ||
               entity.MappedObjectCount != model.MappedObjectCount ||
               entity.RawMemberCount != model.RawMemberCount ||
               entity.MappedMemberCount != model.MappedMemberCount ||
               entity.LinesCovered != model.LinesCovered ||
               entity.LinesValid != model.LinesValid ||
               entity.BranchesCovered != model.BranchesCovered ||
               entity.BranchesValid != model.BranchesValid ||
               entity.ScopeKind != model.ScopeKind ||
               entity.ReportRole != model.ReportRole ||
               entity.ExperimentRunId != model.ExperimentRunId ||
               entity.SourceProjectId != sourceProjectId ||
               entity.TestProjectId != testProjectId ||
               entity.TargetFramework != model.TargetFramework;
    }

    private Task<CoverageReportEntity?> FindExistingAsync(CoverageReportModel model)
    {
        return string.IsNullOrWhiteSpace(model.RunId)
            ? _context.CoverageReports.FirstOrDefaultAsync(x =>
                x.RunId == string.Empty && x.Timestamp == model.Timestamp)
            : _context.CoverageReports.FirstOrDefaultAsync(x =>
                x.RunId == model.RunId);
    }

    private static double SanitizeDouble(double value)
    {
        return double.IsFinite(value) ? value : 0.0;
    }
}
