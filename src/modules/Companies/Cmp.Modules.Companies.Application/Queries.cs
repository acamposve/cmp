using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Domain;
using MediatR;

namespace Cmp.Modules.Companies.Application;

/// <summary>Handler de consulta por Id (Doc 03 §3.1).</summary>
public sealed class GetCompanyByIdQueryHandler(ICompanyRepository companies)
    : IQueryHandler<GetCompanyByIdQuery, CompanyResponse>
{
    public async Task<Result<CompanyResponse>> Handle(GetCompanyByIdQuery query, CancellationToken cancellationToken)
    {
        var company = await companies.GetByIdAsync(new CompanyId(query.CompanyId), cancellationToken);
        if (company is null)
        {
            // Anti-enumeración: 404 genérico (Doc 03 §5.1).
            return Result.Failure<CompanyResponse>(Error.NotFound(
                "Companies.NotFound", "Empresa no encontrada."));
        }

        return Result.Success(ToResponse(company));
    }

    internal static CompanyResponse ToResponse(Company company) => new(
        company.Id.Value,
        company.TaxIdentification.Value,
        company.LegalName,
        company.TradeName,
        company.Country.Value,
        company.Address.Value,
        company.Phone.Value,
        company.ContactEmail.Value,
        company.Status.ToString(),
        company.RegisteredAt);
}

/// <summary>Handler de listado paginado con filtros (Doc 03 §3.1, CMP Admin global).</summary>
public sealed class ListCompaniesQueryHandler(ICompanyRepository companies)
    : IQueryHandler<ListCompaniesQuery, IReadOnlyList<CompanyResponse>>
{
    public async Task<Result<IReadOnlyList<CompanyResponse>>> Handle(ListCompaniesQuery query, CancellationToken cancellationToken)
    {
        CompanyStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status)
            && Enum.TryParse<CompanyStatus>(query.Status, ignoreCase: true, out var parsed))
        {
            status = parsed;
        }

        var items = await companies.ListAsync(status, query.SearchText, query.Page, query.PageSize, cancellationToken);

        return Result.Success<IReadOnlyList<CompanyResponse>>(
            items.Select(GetCompanyByIdQueryHandler.ToResponse).ToList());
    }
}
