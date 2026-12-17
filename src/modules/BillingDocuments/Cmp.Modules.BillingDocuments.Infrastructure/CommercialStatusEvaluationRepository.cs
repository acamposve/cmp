using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>Repositorio EF Core de las fotografías diarias de estado comercial (Doc 08 §5.3).</summary>
public sealed class CommercialStatusEvaluationRepository(BillingDocumentsDbContext dbContext)
    : ICommercialStatusEvaluationRepository
{
    public async Task<CommercialStatusEvaluation?> GetLatestByCompanyAsync(
        Guid companyId, CancellationToken ct = default)
        => await dbContext.CommercialStatusEvaluations
            .Where(e => e.CompanyId == companyId)
            .OrderByDescending(e => e.EvaluationDate)
            .FirstOrDefaultAsync(ct);

    public async Task AddAsync(CommercialStatusEvaluation evaluation, CancellationToken ct = default)
        => await dbContext.CommercialStatusEvaluations.AddAsync(evaluation, ct);
}
