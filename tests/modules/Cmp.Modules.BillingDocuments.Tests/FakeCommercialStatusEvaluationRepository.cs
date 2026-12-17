using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>Repositorio en memoria de fotografías de estado comercial.</summary>
public sealed class FakeCommercialStatusEvaluationRepository : ICommercialStatusEvaluationRepository
{
    public List<CommercialStatusEvaluation> Evaluations { get; } = [];

    public Task<CommercialStatusEvaluation?> GetLatestByCompanyAsync(
        Guid companyId, CancellationToken ct = default)
        => Task.FromResult(Evaluations
            .Where(e => e.CompanyId == companyId)
            .OrderByDescending(e => e.EvaluationDate)
            .FirstOrDefault());

    public Task AddAsync(CommercialStatusEvaluation evaluation, CancellationToken ct = default)
    {
        Evaluations.Add(evaluation);
        return Task.CompletedTask;
    }
}
