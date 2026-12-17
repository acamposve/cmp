using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.Domain;
using Cmp.Modules.Companies.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Companies.Tests;

/// <summary>
/// Pruebas de handlers de aplicación (Doc 03 §3.1, §5.2): unicidad, idempotencia
/// de transiciones y contrato público de solo lectura.
/// </summary>
public sealed class CompanyApplicationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static RegisterCompanyCommand ValidCommand() => new(
        "12.345.678-9", "Empresa Demo Uno S.A.", "Demo Uno",
        "uy", "Av. Italia 1234", "11300", "Montevideo", "UY",
        "+598 2 619 5000", "Contact@Demo.Com");

    [Fact]
    public async Task RegisterCompanyDuplicateTaxIdReturnsConflict()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(ValidCommand(), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Companies.TaxId.Duplicate");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [Fact]
    public async Task RegisterCompanyInvalidPhoneReturnsValidationError()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));
        var command = ValidCommand() with { Phone = "099111222" }; // sin '+'

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Companies.Phone.Invalid");
    }

    [Fact]
    public async Task RegisterCompanyValidCommandAddsCompanyToRepository()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await repository.Received(1).AddAsync(Arg.Any<Company>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SuspendCompanyAlreadySuspendedIsIdempotent()
    {
        var company = Company.Register(
            TaxIdentification.Create("12.345.678-9")!, "A", "A",
            CountryCode.Create("UY")!,
            InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("a@b.com")!, FixedNow);
        company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow);
        company.ClearDomainEvents();

        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>())
            .Returns(company);

        var handler = new SuspendCompanyForDelinquencyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new SuspendCompanyForDelinquencyCommand(company.Id.Value, "mora", Guid.CreateVersion7()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.DomainEvents.ShouldBeEmpty(); // sin evento duplicado (Doc 03 §3.1)
    }

    [Fact]
    public async Task DeactivateCompanyAlreadyDeactivatedIsIdempotent()
    {
        var company = Company.Register(
            TaxIdentification.Create("12.345.678-9")!, "A", "A",
            CountryCode.Create("UY")!,
            InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("a@b.com")!, FixedNow);
        company.Deactivate("baja", FixedNow);
        company.ClearDomainEvents();

        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>())
            .Returns(company);

        var accessor = new TestTenantAccessor(new TenantContext(company.Id.Value, null, null, false, Guid.CreateVersion7()));
        var handler = new DeactivateCompanyCommandHandler(repository, accessor, new FixedClock(FixedNow));

        var result = await handler.Handle(new DeactivateCompanyCommand("otra baja"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCompanyByIdNotFoundReturnsNotFoundError()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>())
            .Returns((Company?)null);

        var handler = new GetCompanyByIdQueryHandler(repository);

        var result = await handler.Handle(new GetCompanyByIdQuery(Guid.CreateVersion7()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task CompaniesApiGetStatusUnknownCompanyReturnsNotFoundStatus()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>())
            .Returns((Company?)null);

        var api = new CompaniesApi(repository);

        var status = await api.GetStatusAsync(Guid.CreateVersion7());

        status.Status.ShouldBe("NotFound");
    }

    [Fact]
    public async Task CompaniesApiListsActiveOrSuspendedCompanies()
    {
        var company = Company.Register(
            TaxIdentification.Create("12.345.678-9")!, "A", "A",
            CountryCode.Create("UY")!,
            InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("a@b.com")!, FixedNow);

        var repository = Substitute.For<ICompanyRepository>();
        repository.ListActiveOrSuspendedAsync(Arg.Any<CancellationToken>())
            .Returns(new List<Company> { company });

        var api = new CompaniesApi(repository);
        var result = await api.ListActiveOrSuspendedAsync();

        result.ShouldHaveSingleItem().Status.ShouldBe("Active");
    }

    [Fact]
    public async Task CompaniesApiGetByIdsFiltersToVisibleCompanies()
    {
        var company = Company.Register(
            TaxIdentification.Create("12.345.678-9")!, "A", "A",
            CountryCode.Create("UY")!,
            InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("a@b.com")!, FixedNow);

        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>())
            .Returns(company, (Company?)null);

        var api = new CompaniesApi(repository);

        var result = await api.GetByIdsAsync([Guid.CreateVersion7(), Guid.CreateVersion7()]);

        result.Count.ShouldBe(1);
    }
}

/// <summary>Reloj fijo para pruebas deterministas (constitution §23.5).</summary>
public sealed class FixedClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow => utcNow;
}

/// <summary>Accessor de contexto de prueba.</summary>
public sealed class TestTenantAccessor(TenantContext context) : ITenantContextAccessor
{
    private TenantContext _context = context;

    public TenantContext Current => _context;

    public void SetContext(TenantContext tenantContext) => _context = tenantContext;

    public TenantContext Clear()
    {
        var previous = _context;
        _context = TenantContext.Empty;
        return previous;
    }
}
