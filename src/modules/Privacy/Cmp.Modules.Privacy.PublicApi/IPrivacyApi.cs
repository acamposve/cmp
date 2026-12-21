namespace Cmp.Modules.Privacy.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Privacy (Doc 13 §5.1, Doc 01 §4.2).
/// Consultado por Identity al registrar/invitar usuarios (verificación de aceptación
/// de términos y consentimientos requeridos) y por Audit (verificación de evidencias).
/// Solo lectura; las operaciones viajan por los endpoints REST (Doc 13 §5.2).
/// </summary>
public interface IPrivacyApi
{
    /// <summary>Indica si el usuario tiene aceptados y vigentes los consentimientos
    /// requeridos para operar (consumido por Identity al registrar/invitar usuarios).</summary>
    Task<bool> HasRequiredConsentsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Consentimientos vigentes de un usuario por finalidad.</summary>
    Task<IReadOnlyList<ConsentSummaryDto>> GetActiveConsentsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Estado de un consentimiento específico (versión de texto, vigencia, revocación).</summary>
    Task<ConsentSummaryDto?> GetConsentAsync(Guid consentId, CancellationToken ct = default);

    /// <summary>Solicitudes de titulares abiertas de una empresa (para dashboard y SLA).</summary>
    Task<IReadOnlyList<DataSubjectRequestSummaryDto>> GetOpenRequestsAsync(
        Guid? companyId, CancellationToken ct = default);

    /// <summary>Indica si un UserId ya fue sometido a Crypto-Shredding (consumido por
    /// Identity en flujos de re-registro y por Audit para verificación de evidencias).</summary>
    Task<bool> IsShreddedAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Resumen de consentimiento para otros módulos (sin PII, Doc 13 §5.1).</summary>
public sealed record ConsentSummaryDto(
    Guid ConsentId,
    Guid UserId,
    string Purpose,
    string LegalBasis,
    string TextVersion,
    DateTimeOffset GrantedAtUtc,
    string Status,
    DateTimeOffset? RevokedAtUtc,
    Guid? EvidenceDocumentId);

/// <summary>Resumen de solicitud de titular para otros módulos (sin PII, Doc 13 §5.1).</summary>
public sealed record DataSubjectRequestSummaryDto(
    Guid RequestId,
    Guid UserId,
    string RequestType,
    string Status,
    DateTimeOffset SubmittedAtUtc,
    DateTimeOffset DueAtUtc,
    DateTimeOffset? ResolvedAtUtc);
