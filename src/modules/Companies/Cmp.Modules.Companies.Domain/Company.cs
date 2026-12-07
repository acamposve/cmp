using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Agregado raíz del módulo Companies (Doc 03 §2.1). Toda transición de estado
/// genera un evento de dominio; la baja es siempre lógica (constitution §10.4).
/// </summary>
public sealed class Company : AggregateRoot<CompanyId>, ITenantEntity
{
    /// <summary>Empresa propietaria de la entidad. Para el agregado raíz coincide con Id (RLS, Doc 01 §5.1).</summary>
    public Guid CompanyId { get; private set; }

    /// <summary>Implementación de ITenantEntity: permite a CmpDbContextBase asignar
    /// el CompanyId del contexto en entidades nuevas sin exponer un setter público.</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    public TaxIdentification TaxIdentification { get; private set; } = null!;

    public string LegalName { get; private set; } = null!;

    public string TradeName { get; private set; } = null!;

    public CountryCode Country { get; private set; } = null!;

    public InternationalAddress Address { get; private set; } = null!;

    public PhoneE164 Phone { get; private set; } = null!;

    public EmailAddress ContactEmail { get; private set; } = null!;

    public CompanyStatus Status { get; private set; }

    public DateTimeOffset RegisteredAt { get; private set; }

    public DateTimeOffset? SuspendedAt { get; private set; }

    public DateTimeOffset? DeactivatedAt { get; private set; }

    private Company(CompanyId id) : base(id)
    {
    }

    /// <summary>
    /// Única vía de creación: registra la empresa en estado Active (Doc 03 §2.1).
    /// </summary>
    public static Company Register(
        TaxIdentification taxIdentification,
        string legalName,
        string tradeName,
        CountryCode country,
        InternationalAddress address,
        PhoneE164 phone,
        EmailAddress contactEmail,
        DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(legalName))
        {
            throw new ArgumentException("La razón social es obligatoria.", nameof(legalName));
        }

        if (string.IsNullOrWhiteSpace(tradeName))
        {
            throw new ArgumentException("El nombre comercial es obligatorio.", nameof(tradeName));
        }

        var company = new Company(new CompanyId(Guid.CreateVersion7()));

        // Para el agregado raíz Company, CompanyId == Id (la empresa es su propio tenant).
        company.CompanyId = company.Id.Value;
        company.TaxIdentification = taxIdentification;
        company.LegalName = legalName.Trim();
        company.TradeName = tradeName.Trim();
        company.Country = country;
        company.Address = address;
        company.Phone = phone;
        company.ContactEmail = contactEmail;
        company.Status = CompanyStatus.Active;
        company.RegisteredAt = occurredAtUtc;

        company.AddDomainEvent(new CompanyCreatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, company.Id.Value));

        return company;
    }

    /// <summary>
    /// Suspensión por mora: solo desde Active, motivo obligatorio (Doc 03 §2.2).
    /// La decisión proviene de la política de mora (BillingDocuments/Subscriptions);
    /// Companies solo ejecuta la transición (Doc 03 §5.1).
    /// </summary>
    public void SuspendForDelinquency(string reason, Guid correlationId, DateTimeOffset occurredAtUtc)
    {
        if (Status != CompanyStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo una empresa Active puede suspenderse por mora. Estado actual: {Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de suspensión es obligatorio.", nameof(reason));
        }

        Status = CompanyStatus.Suspended;
        SuspendedAt = occurredAtUtc;

        AddDomainEvent(new CompanySuspendedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, reason.Trim(), correlationId));
    }

    /// <summary>
    /// Reactivación automática al regularizar la deuda: solo desde Suspended (Doc 03 §2.2).
    /// </summary>
    public void ReactivateFromDelinquency(DateTimeOffset occurredAtUtc)
    {
        if (Status != CompanyStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Solo una empresa Suspended puede reactivarse por regularización de mora. Estado actual: {Status}.");
        }

        Status = CompanyStatus.Active;
        SuspendedAt = null;

        AddDomainEvent(new CompanyReactivatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value));
    }

    /// <summary>
    /// Baja lógica administrativa: desde Active o Suspended, motivo obligatorio (Doc 03 §2.2).
    /// No elimina datos (constitution §10.4).
    /// </summary>
    public void Deactivate(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status == CompanyStatus.Deactivated)
        {
            throw new InvalidOperationException("La empresa ya está dada de baja (Deactivated).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la baja es obligatorio.", nameof(reason));
        }

        Status = CompanyStatus.Deactivated;
        DeactivatedAt = occurredAtUtc;

        AddDomainEvent(new CompanyDeactivatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, reason.Trim()));
    }

    /// <summary>
    /// Reactivación administrativa excepcional: solo desde Deactivated, motivo
    /// obligatorio, auditada (Doc 03 §2.2).
    /// </summary>
    public void AdministrativelyReactivate(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status != CompanyStatus.Deactivated)
        {
            throw new InvalidOperationException(
                $"Solo una empresa Deactivated puede reactivarse administrativamente. Estado actual: {Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la reactivación administrativa es obligatorio.", nameof(reason));
        }

        Status = CompanyStatus.Active;
        DeactivatedAt = null;

        AddDomainEvent(new CompanyReactivatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value));
    }

    /// <summary>
    /// Actualiza el perfil. Permitido en Active o Suspended; prohibido en
    /// Deactivated (Doc 03 §2.1, invariante 4).
    /// </summary>
    public void UpdateProfile(
        string legalName,
        string tradeName,
        InternationalAddress address,
        PhoneE164 phone,
        EmailAddress contactEmail,
        DateTimeOffset occurredAtUtc)
    {
        if (Status == CompanyStatus.Deactivated)
        {
            throw new InvalidOperationException(
                "Una empresa Deactivated no admite actualización de perfil (Doc 03 §2.1, invariante 4).");
        }

        if (string.IsNullOrWhiteSpace(legalName))
        {
            throw new ArgumentException("La razón social es obligatoria.", nameof(legalName));
        }

        if (string.IsNullOrWhiteSpace(tradeName))
        {
            throw new ArgumentException("El nombre comercial es obligatorio.", nameof(tradeName));
        }

        LegalName = legalName.Trim();
        TradeName = tradeName.Trim();
        Address = address;
        Phone = phone;
        ContactEmail = contactEmail;
    }
}
