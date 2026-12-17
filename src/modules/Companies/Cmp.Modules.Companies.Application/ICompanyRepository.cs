using Cmp.Modules.Companies.Domain;

namespace Cmp.Modules.Companies.Application;

/// <summary>
/// Repositorio del agregado Company (Doc 01 §4.1). La implementación EF Core
/// aplica el filtro de tenant (capa 1) y RLS lo respalda (capa 2, Doc 03 §4.1).
/// </summary>
public interface ICompanyRepository
{
    Task<Company?> GetByIdAsync(CompanyId id, CancellationToken ct = default);

    Task<bool> ExistsByTaxIdentificationAsync(TaxIdentification taxId, CancellationToken ct = default);

    Task AddAsync(Company company, CancellationToken ct = default);

    /// <summary>Lista paginada con filtros por estado y texto (Doc 03 §3.1).</summary>
    Task<IReadOnlyList<Company>> ListAsync(
        CompanyStatus? status, string? searchText, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Empresas evaluables por la política de mora (Active o Suspended,
    /// Doc 08 §5.2). Consulta de plataforma; el RLS/EF filtra según contexto.</summary>
    Task<IReadOnlyList<Company>> ListActiveOrSuspendedAsync(CancellationToken ct = default);
}
