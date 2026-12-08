using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Domain;
using Cmp.Modules.Companies.PublicApi;
using MediatR;

namespace Cmp.Modules.Companies.Application;

/// <summary>
/// Registra una nueva empresa (Doc 03 §3.1). Valida unicidad global de
/// TaxIdentification (consulta previa; el índice único de PostgreSQL es la última
/// línea de defensa ante carreras, Doc 03 §2.1 invariante 1) y emite CompanyCreated.
/// </summary>
public sealed class RegisterCompanyCommandHandler(
    ICompanyRepository companies,
    IClock clock)
    : ICommandHandler<RegisterCompanyCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterCompanyCommand command, CancellationToken cancellationToken)
    {
        var taxId = TaxIdentification.Create(command.TaxIdentification);
        if (taxId is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Companies.TaxId.Invalid", "La identificación fiscal no cumple el formato requerido."));
        }

        // Unicidad global: consulta previa (Doc 03 §2.1 invariante 1).
        if (await companies.ExistsByTaxIdentificationAsync(taxId, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Companies.TaxId.Duplicate", "Ya existe una empresa con esa identificación fiscal."));
        }

        var country = CountryCode.Create(command.Country);
        if (country is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Companies.Country.Invalid", "El código de país debe ser ISO 3166-1 alpha-2."));
        }

        var address = InternationalAddress.Create(command.Street, command.City, command.PostalCode, command.AddressCountry);
        if (address is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Companies.Address.Invalid", "La dirección internacional está incompleta."));
        }

        var phone = PhoneE164.Create(command.Phone);
        if (phone is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Companies.Phone.Invalid", "El teléfono debe cumplir E.164 (+ y 8-15 dígitos)."));
        }

        var email = EmailAddress.Create(command.ContactEmail);
        if (email is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Companies.Email.Invalid", "El email de contacto no cumple RFC 5322."));
        }

        var company = Company.Register(
            taxId, command.LegalName, command.TradeName,
            country, address, phone, email, clock.UtcNow);

        await companies.AddAsync(company, cancellationToken);

        return Result.Success(company.Id.Value);
        // La persistencia y el encolado en Outbox los realiza IUnitOfWork
        // (Doc 10 §4.1) dentro de la misma transacción RLS.
    }
}
