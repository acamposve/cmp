namespace Cmp.Modules.Companies.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Companies (Doc 03 §3.2, Doc 01 §4.2).
/// Solo lectura: otros módulos consultan estado, nunca mutan Company.
/// </summary>
public interface ICompaniesApi
{
    Task<CompanySummaryDto?> GetByIdAsync(Guid companyId, CancellationToken ct = default);

    Task<CompanyStatusDto> GetStatusAsync(Guid companyId, CancellationToken ct = default);

    Task<bool> ExistsAsync(Guid companyId, CancellationToken ct = default);

    Task<IReadOnlyList<CompanySummaryDto>> GetByIdsAsync(
        IEnumerable<Guid> companyIds, CancellationToken ct = default);

    /// <summary>Empresas evaluables por la política de mora: Active o Suspended
    /// (una empresa Deactivated no recibe evaluación, Doc 08 §5.2). Solo lectura.</summary>
    Task<IReadOnlyList<CompanySummaryDto>> ListActiveOrSuspendedAsync(CancellationToken ct = default);
}

/// <summary>Resumen de empresa para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record CompanySummaryDto(
    Guid Id,
    string LegalName,
    string TradeName,
    string Status);

/// <summary>Estado de una empresa para otros módulos (inmutable).</summary>
public sealed record CompanyStatusDto(Guid Id, string Status);
