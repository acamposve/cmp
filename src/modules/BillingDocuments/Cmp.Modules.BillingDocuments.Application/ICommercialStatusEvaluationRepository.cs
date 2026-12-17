using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Persistencia de las fotografías diarias de estado comercial (Doc 08 §5.3).
/// La clave de idempotencia lógica es (company_id, evaluation_date).
/// </summary>
public interface ICommercialStatusEvaluationRepository
{
    /// <summary>Última evaluación conocida de la empresa (hoy o un día comercial anterior).</summary>
    Task<CommercialStatusEvaluation?> GetLatestByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task AddAsync(CommercialStatusEvaluation evaluation, CancellationToken ct = default);
}
