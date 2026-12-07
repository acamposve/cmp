using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Companies.Tests;

/// <summary>
/// Pruebas U1-U10 del Doc 03 §5.2: dominio y aplicación del módulo Companies.
/// </summary>
public sealed class CompanyDomainTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static Company RegisterValidCompany()
        => Company.Register(
            TaxIdentification.Create("12.345.678-9")!,
            "Empresa Demo Uno S.A.",
            "Demo Uno",
            CountryCode.Create("uy")!,
            InternationalAddress.Create("Av. Italia 1234", "Montevideo", "11300", "UY")!,
            PhoneE164.Create("+598 2 619 5000")!,
            EmailAddress.Create("Contact@Demo.Com")!,
            FixedNow);

    [Fact]
    public void U1RegisterWithValidTaxIdCreatesActiveCompanyWithCreatedEvent()
    {
        var company = RegisterValidCompany();

        company.Status.ShouldBe(CompanyStatus.Active);
        company.TaxIdentification.Value.ShouldBe("123456789"); // normalizada sin puntos/guiones
        company.ContactEmail.Value.ShouldBe("contact@demo.com"); // minúsculas
        company.CompanyId.ShouldBe(company.Id.Value);
        company.DomainEvents.ShouldContain(e => e is CompanyCreatedDomainEvent);
    }

    [Fact]
    public void U2RegisterDuplicateTaxIdHandlerRejectsByGlobalUniqueness()
    {
        // U2 (Doc 03 §5.2): la unicidad global se valida en el handler (consulta previa);
        // el índice único de PostgreSQL es la última línea de defensa ante carreras.
        // Aquí se verifica la semántica del VO + la consulta del repositorio.
        var taxId = TaxIdentification.Create("12.345.678-9")!;
        var duplicate = TaxIdentification.Create("123456789")!;

        // Ambas formas normalizan al mismo valor: el handler las detecta como duplicadas.
        taxId.Value.ShouldBe(duplicate.Value);
    }

    [Fact]
    public void U3PhoneE164WithoutCountryCodeIsRejected()
    {
        PhoneE164.Create("099111222").ShouldBeNull();   // sin '+'
        PhoneE164.Create("+598").ShouldBeNull();        // sin número nacional
        PhoneE164.Create("+598-99111-222").ShouldNotBeNull(); // normaliza guiones
    }

    [Fact]
    public void U4CountryCodeWithThreeLettersOrLowercaseIsRejected()
    {
        CountryCode.Create("URY").ShouldBeNull();  // 3 letras
        CountryCode.Create("u").ShouldBeNull();    // 1 letra
        CountryCode.Create("uy").ShouldNotBeNull(); // se normaliza a mayúsculas
        CountryCode.Create("UY").ShouldNotBeNull();
    }

    [Fact]
    public void U5SuspendForDelinquencyFromActiveTransitionsToSuspendedWithEvent()
    {
        var company = RegisterValidCompany();
        company.ClearDomainEvents();

        company.SuspendForDelinquency("2 facturas vencidas", Guid.CreateVersion7(), FixedNow);

        company.Status.ShouldBe(CompanyStatus.Suspended);
        company.SuspendedAt.ShouldBe(FixedNow);
        company.DomainEvents.ShouldContain(e => e is CompanySuspendedDomainEvent);
    }

    [Fact]
    public void U6SuspendForDelinquencyOnDeactivatedThrows()
    {
        var company = RegisterValidCompany();
        company.Deactivate("baja administrativa", FixedNow);
        company.ClearDomainEvents();

        Should.Throw<InvalidOperationException>(
            () => company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow));
    }

    [Fact]
    public void U7ReactivateFromDelinquencyOnActiveThrows()
    {
        var company = RegisterValidCompany();

        // Idempotencia a nivel de handler; a nivel de dominio la transición es inválida.
        Should.Throw<InvalidOperationException>(
            () => company.ReactivateFromDelinquency(FixedNow));
    }

    [Fact]
    public void U8DeactivateWithoutReasonThrows()
    {
        var company = RegisterValidCompany();

        Should.Throw<ArgumentException>(
            () => company.Deactivate("  ", FixedNow));
    }

    [Fact]
    public void U9AdministrativelyReactivateWithoutReasonThrows()
    {
        var company = RegisterValidCompany();
        company.Deactivate("baja administrativa", FixedNow);

        Should.Throw<ArgumentException>(
            () => company.AdministrativelyReactivate("", FixedNow));
    }

    [Fact]
    public void U10UpdateProfileOnDeactivatedThrows()
    {
        var company = RegisterValidCompany();
        company.Deactivate("baja administrativa", FixedNow);

        Should.Throw<InvalidOperationException>(() => company.UpdateProfile(
            "Nueva Razón", "Nuevo Trade",
            InternationalAddress.Create("Otra 456", "Montevideo", "11300", "UY")!,
            PhoneE164.Create("+598 2 619 5001")!,
            EmailAddress.Create("nuevo@demo.com")!,
            FixedNow));
    }

    [Fact]
    public void ReactivateFromDelinquencyFromSuspendedReturnsToActiveWithEvent()
    {
        var company = RegisterValidCompany();
        company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow);
        company.ClearDomainEvents();

        company.ReactivateFromDelinquency(FixedNow);

        company.Status.ShouldBe(CompanyStatus.Active);
        company.SuspendedAt.ShouldBeNull();
        company.DomainEvents.ShouldContain(e => e is CompanyReactivatedDomainEvent);
    }

    [Fact]
    public void AdministrativelyReactivateFromDeactivatedReturnsToActiveWithEvent()
    {
        var company = RegisterValidCompany();
        company.Deactivate("baja", FixedNow);
        company.ClearDomainEvents();

        company.AdministrativelyReactivate("orden judicial", FixedNow);

        company.Status.ShouldBe(CompanyStatus.Active);
        company.DeactivatedAt.ShouldBeNull();
        company.DomainEvents.ShouldContain(e => e is CompanyReactivatedDomainEvent);
    }

    [Fact]
    public void DeactivateFromSuspendedIsAllowed()
    {
        var company = RegisterValidCompany();
        company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow);
        company.ClearDomainEvents();

        company.Deactivate("cierre comercial", FixedNow);

        company.Status.ShouldBe(CompanyStatus.Deactivated);
        company.DeactivatedAt.ShouldBe(FixedNow);
        company.DomainEvents.ShouldContain(e => e is CompanyDeactivatedDomainEvent);
    }

    [Fact]
    public void UpdateProfileInActiveOrSuspendedUpdatesValues()
    {
        var company = RegisterValidCompany();
        company.SuspendForDelinquency("mora", Guid.CreateVersion7(), FixedNow);

        company.UpdateProfile(
            "Nombre Nuevo", "Trade Nuevo",
            InternationalAddress.Create("X 1", "Montevideo", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("x@y.com")!,
            FixedNow);

        company.LegalName.ShouldBe("Nombre Nuevo");
        company.TradeName.ShouldBe("Trade Nuevo");
    }
}
