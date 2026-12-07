using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Companies.Application;

/// <summary>Registra una nueva empresa en estado Active (Doc 03 §3.1, actor CMP Admin).</summary>
public sealed record RegisterCompanyCommand(
    string TaxIdentification,
    string LegalName,
    string TradeName,
    string Country,
    string Street,
    string PostalCode,
    string City,
    string AddressCountry,
    string Phone,
    string ContactEmail) : ICommand<Guid>;

/// <summary>Actualiza el perfil de la empresa del contexto (Doc 03 §3.1).</summary>
public sealed record UpdateCompanyProfileCommand(
    string LegalName,
    string TradeName,
    string Street,
    string PostalCode,
    string City,
    string AddressCountry,
    string Phone,
    string ContactEmail) : ICommand;

/// <summary>Suspensión por mora: solo invocable por el Worker (Doc 03 §3.1, §5.1).</summary>
public sealed record SuspendCompanyForDelinquencyCommand(
    Guid CompanyId,
    string Reason,
    Guid CorrelationId) : ICommand;

/// <summary>Reactivación automática por regularización de deuda: solo Worker (Doc 03 §3.1).</summary>
public sealed record ReactivateCompanyFromDelinquencyCommand(Guid CompanyId) : ICommand;

/// <summary>Baja lógica administrativa (Doc 03 §3.1, actor CMP Admin).</summary>
public sealed record DeactivateCompanyCommand(string Reason) : ICommand;

/// <summary>Reactivación administrativa excepcional (Doc 03 §3.1, CMP Admin con acceso completo).</summary>
public sealed record AdministrativelyReactivateCompanyCommand(Guid CompanyId, string Reason) : ICommand;

/// <summary>Obtiene la empresa por Id (Doc 03 §3.1).</summary>
public sealed record GetCompanyByIdQuery(Guid CompanyId) : IQuery<CompanyResponse>;

/// <summary>Lista paginada con filtros por estado y texto (Doc 03 §3.1, CMP Admin global).</summary>
public sealed record ListCompaniesQuery(
    string? Status = null,
    string? SearchText = null,
    int Page = 1,
    int PageSize = 20) : IQuery<IReadOnlyList<CompanyResponse>>;

/// <summary>Respuesta de consulta de empresa.</summary>
public sealed record CompanyResponse(
    Guid Id,
    string TaxIdentification,
    string LegalName,
    string TradeName,
    string Country,
    string Address,
    string Phone,
    string ContactEmail,
    string Status,
    DateTimeOffset RegisteredAtUtc);
