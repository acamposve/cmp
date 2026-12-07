using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Domain;
using MediatR;

namespace Cmp.Modules.Companies.Application;

/// <summary>
/// Actualiza el perfil de la empresa del contexto (Doc 03 §3.1). El CompanyId
/// proviene SIEMPRE de ITenantContextAccessor, nunca del frontend (constitution §4.2).
/// </summary>
public sealed class UpdateCompanyProfileCommandHandler(
    ICompanyRepository companies,
    ITenantContextAccessor tenantContextAccessor,
    IClock clock)
    : ICommandHandler<UpdateCompanyProfileCommand>
{
    public async Task<Result> Handle(UpdateCompanyProfileCommand command, CancellationToken cancellationToken)
    {
        var tenant = tenantContextAccessor.Current;
        if (tenant.CompanyId is null)
        {
            return Result.Failure(Error.Unauthorized(
                "Companies.Context.Missing", "Sin contexto de empresa autenticado."));
        }

        var company = await companies.GetByIdAsync(new CompanyId(tenant.CompanyId.GetValueOrDefault()), cancellationToken);
        if (company is null)
        {
            // Anti-enumeración: 404 genérico (Doc 03 §5.1).
            return Result.Failure(Error.NotFound(
                "Companies.NotFound", "Empresa no encontrada."));
        }

        var address = InternationalAddress.Create(command.Street, command.City, command.PostalCode, command.AddressCountry);
        if (address is null)
        {
            return Result.Failure(Error.Validation(
                "Companies.Address.Invalid", "La dirección internacional está incompleta."));
        }

        var phone = PhoneE164.Create(command.Phone);
        if (phone is null)
        {
            return Result.Failure(Error.Validation(
                "Companies.Phone.Invalid", "El teléfono debe cumplir E.164 (+ y 8-15 dígitos)."));
        }

        var email = EmailAddress.Create(command.ContactEmail);
        if (email is null)
        {
            return Result.Failure(Error.Validation(
                "Companies.Email.Invalid", "El email de contacto no cumple RFC 5322."));
        }

        company.UpdateProfile(
            command.LegalName, command.TradeName, address, phone, email, clock.UtcNow);

        return Result.Success();
    }
}

/// <summary>
/// Suspensión por mora (Doc 03 §3.1). Solo el Worker la invoca: no existe endpoint
/// HTTP (Doc 03 §5.1). Idempotente: re-aplicar no duplica eventos.
/// </summary>
public sealed class SuspendCompanyForDelinquencyCommandHandler(
    ICompanyRepository companies,
    IClock clock)
    : ICommandHandler<SuspendCompanyForDelinquencyCommand>
{
    public async Task<Result> Handle(SuspendCompanyForDelinquencyCommand command, CancellationToken cancellationToken)
    {
        var company = await companies.GetByIdAsync(new CompanyId(command.CompanyId), cancellationToken);
        if (company is null)
        {
            return Result.Failure(Error.NotFound("Companies.NotFound", "Empresa no encontrada."));
        }

        // Idempotencia (Doc 03 §3.1): si ya está suspendida, éxito sin nuevo evento.
        if (company.Status == CompanyStatus.Suspended)
        {
            return Result.Success();
        }

        company.SuspendForDelinquency(command.Reason, command.CorrelationId, clock.UtcNow);

        return Result.Success();
    }
}

/// <summary>
/// Reactivación automática por regularización de deuda (Doc 03 §3.1). Solo Worker.
/// </summary>
public sealed class ReactivateCompanyFromDelinquencyCommandHandler(
    ICompanyRepository companies,
    IClock clock)
    : ICommandHandler<ReactivateCompanyFromDelinquencyCommand>
{
    public async Task<Result> Handle(ReactivateCompanyFromDelinquencyCommand command, CancellationToken cancellationToken)
    {
        var company = await companies.GetByIdAsync(new CompanyId(command.CompanyId), cancellationToken);
        if (company is null)
        {
            return Result.Failure(Error.NotFound("Companies.NotFound", "Empresa no encontrada."));
        }

        // Idempotencia: si ya está Active, éxito sin nuevo evento (Doc 03 §3.1).
        if (company.Status == CompanyStatus.Active)
        {
            return Result.Success();
        }

        company.ReactivateFromDelinquency(clock.UtcNow);

        return Result.Success();
    }
}

/// <summary>
/// Baja lógica administrativa (Doc 03 §3.1). Idempotente: si ya está Deactivated,
/// éxito sin nuevo evento.
/// </summary>
public sealed class DeactivateCompanyCommandHandler(
    ICompanyRepository companies,
    ITenantContextAccessor tenantContextAccessor,
    IClock clock)
    : ICommandHandler<DeactivateCompanyCommand>
{
    public async Task<Result> Handle(DeactivateCompanyCommand command, CancellationToken cancellationToken)
    {
        var tenant = tenantContextAccessor.Current;
        if (tenant.CompanyId is null)
        {
            return Result.Failure(Error.Unauthorized(
                "Companies.Context.Missing", "Sin contexto de empresa autenticado."));
        }

        var company = await companies.GetByIdAsync(new CompanyId(tenant.CompanyId.GetValueOrDefault()), cancellationToken);
        if (company is null)
        {
            return Result.Failure(Error.NotFound("Companies.NotFound", "Empresa no encontrada."));
        }

        if (company.Status == CompanyStatus.Deactivated)
        {
            // Idempotencia (Doc 03 §3.1): ya dada de baja, éxito sin nuevo evento.
            return Result.Success();
        }

        company.Deactivate(command.Reason, clock.UtcNow);

        return Result.Success();
    }
}

/// <summary>
/// Reactivación administrativa excepcional (Doc 03 §3.1). Idempotente.
/// </summary>
public sealed class AdministrativelyReactivateCompanyCommandHandler(
    ICompanyRepository companies,
    IClock clock)
    : ICommandHandler<AdministrativelyReactivateCompanyCommand>
{
    public async Task<Result> Handle(AdministrativelyReactivateCompanyCommand command, CancellationToken cancellationToken)
    {
        var company = await companies.GetByIdAsync(new CompanyId(command.CompanyId), cancellationToken);
        if (company is null)
        {
            return Result.Failure(Error.NotFound("Companies.NotFound", "Empresa no encontrada."));
        }

        if (company.Status == CompanyStatus.Active)
        {
            // Idempotencia: ya activa, éxito sin nuevo evento.
            return Result.Success();
        }

        company.AdministrativelyReactivate(command.Reason, clock.UtcNow);

        return Result.Success();
    }
}
