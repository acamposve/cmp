using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Companies.Tests;

/// <summary>
/// Cobertura adicional de handlers de aplicación (umbral ≥ 80 %, Playbook §1 regla 10):
/// reactivaciones, listado, perfil y errores de contexto.
/// </summary>
public sealed class CompanyApplicationCoverageTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static Company RegisteredCompany() => Company.Register(
        TaxIdentification.Create("12.345.678-9")!, "A", "A",
        CountryCode.Create("UY")!,
        InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
        PhoneE164.Create("+59899111222")!,
        EmailAddress.Create("a@b.com")!, FixedNow);

    [Fact]
    public async Task RegisterCompanyInvalidCountryReturnsValidationError()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));
        var command = new RegisterCompanyCommand(
            "123456789", "A", "A", "URY", "X", "11000", "Mvd", "UY",
            "+59899111222", "a@b.com");

        var result = await handler.Handle(command, CancellationToken.None);

        result.Error.Code.ShouldBe("Companies.Country.Invalid");
    }

    [Fact]
    public async Task RegisterCompanyInvalidAddressReturnsValidationError()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));
        var command = new RegisterCompanyCommand(
            "123456789", "A", "A", "UY", "", "11000", "Mvd", "UY",
            "+59899111222", "a@b.com");

        var result = await handler.Handle(command, CancellationToken.None);

        result.Error.Code.ShouldBe("Companies.Address.Invalid");
    }

    [Fact]
    public async Task RegisterCompanyInvalidEmailReturnsValidationError()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ExistsByTaxIdentificationAsync(Arg.Any<TaxIdentification>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));
        var command = new RegisterCompanyCommand(
            "123456789", "A", "A", "UY", "X", "11000", "Mvd", "UY",
            "+59899111222", "no-es-un-email");

        var result = await handler.Handle(command, CancellationToken.None);

        result.Error.Code.ShouldBe("Companies.Email.Invalid");
    }

    [Fact]
    public async Task RegisterCompanyInvalidTaxIdReturnsValidationError()
    {
        var repository = Substitute.For<ICompanyRepository>();

        var handler = new RegisterCompanyCommandHandler(repository, new FixedClock(FixedNow));
        var command = new RegisterCompanyCommand(
            "12", "A", "A", "UY", "X", "11000", "Mvd", "UY",
            "+59899111222", "a@b.com");

        var result = await handler.Handle(command, CancellationToken.None);

        result.Error.Code.ShouldBe("Companies.TaxId.Invalid");
    }

    [Fact]
    public async Task UpdateCompanyProfileWithoutContextReturnsUnauthorized()
    {
        var repository = Substitute.For<ICompanyRepository>();
        var accessor = new TestTenantAccessor(TenantContext.Empty);

        var handler = new UpdateCompanyProfileCommandHandler(repository, accessor, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new UpdateCompanyProfileCommand("A", "A", "X", "11000", "Mvd", "UY", "+59899111222", "a@b.com"),
            CancellationToken.None);

        result.Error.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task UpdateCompanyProfileValidCommandUpdatesCompany()
    {
        var company = RegisteredCompany();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);
        var accessor = new TestTenantAccessor(
            new TenantContext(company.Id.Value, null, null, false, Guid.CreateVersion7()));

        var handler = new UpdateCompanyProfileCommandHandler(repository, accessor, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new UpdateCompanyProfileCommand("B", "B", "Y", "11100", "Mvd", "UY", "+59899111333", "b@c.com"),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.LegalName.ShouldBe("B");
    }

    [Fact]
    public async Task SuspendCompanyFromActiveTransitionsAndAddsEvent()
    {
        var company = RegisteredCompany();
        company.ClearDomainEvents();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);

        var handler = new SuspendCompanyForDelinquencyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new SuspendCompanyForDelinquencyCommand(company.Id.Value, "mora", Guid.CreateVersion7()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.Status.ShouldBe(CompanyStatus.Suspended);
        company.DomainEvents.ShouldContain(e => e is CompanySuspendedDomainEvent);
    }

    [Fact]
    public async Task SuspendCompanyUnknownReturnsNotFound()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns((Company?)null);

        var handler = new SuspendCompanyForDelinquencyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new SuspendCompanyForDelinquencyCommand(Guid.CreateVersion7(), "mora", Guid.CreateVersion7()),
            CancellationToken.None);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task ReactivateCompanyFromSuspendedTransitionsAndAddsEvent()
    {
        var company = RegisteredCompany();
        company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow);
        company.ClearDomainEvents();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);

        var handler = new ReactivateCompanyFromDelinquencyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new ReactivateCompanyFromDelinquencyCommand(company.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.Status.ShouldBe(CompanyStatus.Active);
        company.DomainEvents.ShouldContain(e => e is CompanyReactivatedDomainEvent);
    }

    [Fact]
    public async Task ReactivateCompanyAlreadyActiveIsIdempotent()
    {
        var company = RegisteredCompany();
        company.ClearDomainEvents();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);

        var handler = new ReactivateCompanyFromDelinquencyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new ReactivateCompanyFromDelinquencyCommand(company.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task DeactivateCompanyFromActiveTransitionsAndAddsEvent()
    {
        var company = RegisteredCompany();
        company.ClearDomainEvents();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);
        var accessor = new TestTenantAccessor(
            new TenantContext(company.Id.Value, null, null, false, Guid.CreateVersion7()));

        var handler = new DeactivateCompanyCommandHandler(repository, accessor, new FixedClock(FixedNow));

        var result = await handler.Handle(new DeactivateCompanyCommand("baja"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.Status.ShouldBe(CompanyStatus.Deactivated);
        company.DomainEvents.ShouldContain(e => e is CompanyDeactivatedDomainEvent);
    }

    [Fact]
    public async Task AdministrativelyReactivateFromDeactivatedTransitionsAndAddsEvent()
    {
        var company = RegisteredCompany();
        company.Deactivate("baja", FixedNow);
        company.ClearDomainEvents();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);

        var handler = new AdministrativelyReactivateCompanyCommandHandler(repository, new FixedClock(FixedNow));

        var result = await handler.Handle(
            new AdministrativelyReactivateCompanyCommand(company.Id.Value, "orden judicial"),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        company.Status.ShouldBe(CompanyStatus.Active);
        company.DomainEvents.ShouldContain(e => e is CompanyReactivatedDomainEvent);
    }

    [Fact]
    public async Task ListCompaniesWithStatusFilterParsesAndReturns()
    {
        var company = RegisteredCompany();
        var repository = Substitute.For<ICompanyRepository>();
        repository.ListAsync(Arg.Any<CompanyStatus?>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<Company> { company });

        var handler = new ListCompaniesQueryHandler(repository);

        var result = await handler.Handle(
            new ListCompaniesQuery(Status: "Active", SearchText: "demo", Page: 1, PageSize: 10),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ListCompaniesWithInvalidStatusIgnoresFilter()
    {
        var repository = Substitute.For<ICompanyRepository>();
        repository.ListAsync(Arg.Any<CompanyStatus?>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<Company>());

        var handler = new ListCompaniesQueryHandler(repository);

        var result = await handler.Handle(
            new ListCompaniesQuery(Status: "NoExiste"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await repository.Received(1).ListAsync(
            null, Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetCompanyByIdExistingReturnsResponse()
    {
        var company = RegisteredCompany();
        var repository = Substitute.For<ICompanyRepository>();
        repository.GetByIdAsync(Arg.Any<CompanyId>(), Arg.Any<CancellationToken>()).Returns(company);

        var handler = new GetCompanyByIdQueryHandler(repository);

        var result = await handler.Handle(new GetCompanyByIdQuery(company.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.LegalName.ShouldBe("A");
        result.Value.Status.ShouldBe("Active");
    }
}
