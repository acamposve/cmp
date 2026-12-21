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
