using Cmp.Modules.Companies.Domain;
using Cmp.Modules.Companies.PublicApi;

namespace Cmp.Modules.Companies.Application;

/// <summary>
/// Implementación del contrato público de solo lectura (Doc 03 §3.2). Respeta el
/// filtro de tenant: otros módulos solo ven empresas de su propio contexto RLS.
/// </summary>
public sealed class CompaniesApi(ICompanyRepository companies) : ICompaniesApi
{
    public async Task<CompanySummaryDto?> GetByIdAsync(Guid companyId, CancellationToken ct = default)
    {
        var company = await companies.GetByIdAsync(new CompanyId(companyId), ct);
        if (company is null)
        {
            return null;
        }

        return new CompanySummaryDto(
            company.Id.Value, company.LegalName, company.TradeName, company.Status.ToString());
    }

    public async Task<CompanyStatusDto> GetStatusAsync(Guid companyId, CancellationToken ct = default)
    {
        var company = await companies.GetByIdAsync(new CompanyId(companyId), ct);
        return company is null
            ? new CompanyStatusDto(companyId, "NotFound")
            : new CompanyStatusDto(company.Id.Value, company.Status.ToString());
    }

    public async Task<bool> ExistsAsync(Guid companyId, CancellationToken ct = default)
        => await companies.GetByIdAsync(new CompanyId(companyId), ct) is not null;

    public async Task<IReadOnlyList<CompanySummaryDto>> GetByIdsAsync(
        IEnumerable<Guid> companyIds, CancellationToken ct = default)
    {
        var result = new List<CompanySummaryDto>();
        foreach (var id in companyIds)
        {
            var company = await companies.GetByIdAsync(new CompanyId(id), ct);
            if (company is not null)
            {
                result.Add(new CompanySummaryDto(
                    company.Id.Value, company.LegalName, company.TradeName, company.Status.ToString()));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<CompanySummaryDto>> ListActiveOrSuspendedAsync(CancellationToken ct = default)
    {
        var result = await companies.ListActiveOrSuspendedAsync(ct);
        return result
            .Select(company => new CompanySummaryDto(
                company.Id.Value, company.LegalName, company.TradeName, company.Status.ToString()))
            .ToList();
    }
}
