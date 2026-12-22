namespace Cmp.Modules.Identity.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Identity (Doc 04 §5.3, Doc 01 §4.2).
/// Solo lectura: otros módulos consultan estado de identidad y membresías, nunca
/// mutan el agregado. Sin PII: los DTOs solo exponen identificadores y estados.
/// </summary>
public interface IIdentityApi
{
    Task<IdentitySummaryDto?> GetByIdAsync(Guid userId, CancellationToken ct = default);

    Task<MembershipStatusDto> GetMembershipStatusAsync(Guid userId, Guid companyId, CancellationToken ct = default);

    Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Búsqueda por email_hash (HMAC-SHA256 con pepper); nunca por email en claro.</summary>
    Task<bool> EmailExistsAsync(byte[] emailHash, CancellationToken ct = default);

    /// <summary>Contadores globales de usuarios para el dashboard (Doc 15 §5.2):
    /// totales y activos. Sin PII: solo contadores enteros (Doc 01 §4.5).</summary>
    Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default);

    /// <summary>Miembros activos de la empresa (cupo de usuarios, Doc 04 §5.1).
    /// Solo lectura, contador entero.</summary>
    Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default);
}

/// <summary>Resumen de identidad para otros módulos (sin PII, Doc 01 §4.5).</summary>
public sealed record IdentitySummaryDto(
    Guid UserId,
    string Status,
    string MfaEnrollmentState);

/// <summary>Estado de una membresía para otros módulos (inmutable).</summary>
public sealed record MembershipStatusDto(Guid MembershipId, string Status);

/// <summary>Membresía de un usuario para otros módulos (inmutable, Doc 04 §5.3).</summary>
public sealed record MembershipDto(Guid MembershipId, Guid CompanyId, string Status);
