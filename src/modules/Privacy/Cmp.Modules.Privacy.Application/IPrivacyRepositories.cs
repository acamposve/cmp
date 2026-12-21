using Cmp.Modules.Privacy.Domain;

namespace Cmp.Modules.Privacy.Application;

/// <summary>Repositorio de consentimientos (Doc 13 §2.1). Tabla multi-tenant con RLS dual.</summary>
public interface IConsentRepository
{
    Task<ConsentRecord?> GetByIdAsync(ConsentId id, CancellationToken ct = default);

    /// <summary>Consentimiento VIGENTE del usuario para una finalidad (ux parcial).</summary>
    Task<ConsentRecord?> GetActiveByUserAndPurposeAsync(Guid userId, string purpose, CancellationToken ct = default);

    Task<IReadOnlyList<ConsentRecord>> ListByUserAsync(Guid userId, CancellationToken ct = default);

    Task AddAsync(ConsentRecord consent, CancellationToken ct = default);
}

/// <summary>Repositorio de solicitudes de titulares (Doc 13 §2.3). Tabla multi-tenant con RLS dual.</summary>
public interface IDataSubjectRequestRepository
{
    Task<DataSubjectRequest?> GetByIdAsync(DataSubjectRequestId id, CancellationToken ct = default);

    Task<IReadOnlyList<DataSubjectRequest>> ListByUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Cola de trabajo: solicitudes abiertas (para Company Admin con RLS de empresa
    /// o Privacy Admin global con bypass auditado).</summary>
    Task<IReadOnlyList<DataSubjectRequest>> ListOpenAsync(CancellationToken ct = default);

    /// <summary>Solicitudes abiertas próximas a vencer (75 % del plazo) o vencidas (PrivacySlaJob).</summary>
    Task<IReadOnlyList<DataSubjectRequest>> ListSlaAlertsAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    Task AddAsync(DataSubjectRequest request, CancellationToken ct = default);
}

/// <summary>Repositorio de bloqueos legales (Doc 13 §4.2). Tabla multi-tenant con RLS dual.</summary>
public interface ILegalHoldRepository
{
    Task<LegalHold?> GetByIdAsync(LegalHoldId id, CancellationToken ct = default);

    /// <summary>Bloqueos vigentes del titular (validación previa al shredding, Doc 13 §4.2).</summary>
    Task<IReadOnlyList<LegalHold>> ListActiveByUserAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Historial completo de bloqueos de un titular (evidencia de retención).</summary>
    Task<IReadOnlyList<LegalHold>> ListByUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Cola global de bloqueos (Privacy Admin, bypass auditado).</summary>
    Task<IReadOnlyList<LegalHold>> ListAllAsync(CancellationToken ct = default);

    Task AddAsync(LegalHold hold, CancellationToken ct = default);

    Task UpdateAsync(LegalHold hold, CancellationToken ct = default);
}

/// <summary>
/// Repositorio de evidencias append-only de ejecución de Crypto-Shredding
/// (Doc 13 §4.1 paso 5, §4.3 regla 4). Insert-only: jamás se actualizan ni borran.
/// </summary>
public interface IShreddingExecutionRepository
{
    Task AddAsync(ShreddingExecution execution, CancellationToken ct = default);

    Task<IReadOnlyList<ShreddingExecution>> ListByUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Ejecuciones recientes para la re-verificación periódica del Worker.</summary>
    Task<IReadOnlyList<ShreddingExecution>> ListRecentAsync(int limit, CancellationToken ct = default);
}
