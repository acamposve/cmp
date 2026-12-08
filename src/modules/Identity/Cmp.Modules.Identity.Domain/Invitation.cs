using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Invitación de un usuario a una empresa (Doc 04 §5.1). Multi-tenant
/// (ITenantEntity, company_id NOT NULL, RLS estricta, Doc 02 §3.2). Una sola
/// invitación Pending por email_hash y empresa (ux_invitations_pending). El token
/// de invitación es opaco de un solo uso: en BD solo su hash SHA-256 (Doc 04 §2.3).
/// </summary>
public sealed class Invitation : AggregateRoot<InvitationId>, ITenantEntity
{
    /// <summary>Empresa invitadora (discriminador RLS). NOT NULL por diseño multi-tenant.</summary>
    public Guid CompanyId { get; private set; }

    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    /// <summary>HMAC-SHA256(email normalizado, pepper) — sin PII en claro (Doc 04 §2.2).</summary>
    public byte[] EmailHash { get; private set; } = null!;

    /// <summary>Email cifrado AES-256-GCM con la clave individual de la invitación.</summary>
    public byte[]? EmailCiphertext { get; private set; }

    public string EmailKeyId { get; private set; } = null!;

    /// <summary>SHA-256 del token opaco de un solo uso (Doc 04 §2.3).</summary>
    public byte[] TokenHash { get; private set; } = null!;

    public InvitationStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>Usuario que aceptó la invitación (existente o recién creado).</summary>
    public Guid? AcceptedByUserId { get; private set; }

    private Invitation(InvitationId id) : base(id)
    {
    }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private Invitation()
        : base(default)
    {
        EmailHash = [];
        EmailKeyId = string.Empty;
        TokenHash = [];
    }

    /// <summary>Única vía de creación: invitación Pending con vencimiento obligatorio (Doc 04 §5.1).</summary>
    public static Invitation Create(
        Guid companyId,
        byte[] emailHash,
        byte[] emailCiphertext,
        string emailKeyId,
        byte[] tokenHash,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset occurredAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La invitación exige CompanyId NOT NULL (Doc 02 §3.2).", nameof(companyId));
        }

        if (emailHash.Length != 32)
        {
            throw new ArgumentException("El email_hash debe ser HMAC-SHA256 (32 bytes).", nameof(emailHash));
        }

        if (emailCiphertext is null || emailCiphertext.Length == 0)
        {
            throw new ArgumentException("El email cifrado es obligatorio.", nameof(emailCiphertext));
        }

        if (tokenHash.Length != 32)
        {
            throw new ArgumentException("El hash del token debe ser SHA-256 (32 bytes).", nameof(tokenHash));
        }

        if (expiresAtUtc <= occurredAtUtc)
        {
            throw new ArgumentException("La invitación debe vencer en el futuro.", nameof(expiresAtUtc));
        }

        var invitation = new Invitation(new InvitationId(Guid.CreateVersion7()))
        {
            CompanyId = companyId,
            EmailHash = emailHash,
            EmailCiphertext = emailCiphertext,
            EmailKeyId = emailKeyId,
            TokenHash = tokenHash,
            Status = InvitationStatus.Pending,
            CreatedAt = occurredAtUtc,
            ExpiresAt = expiresAtUtc
        };

        invitation.AddDomainEvent(new InvitationCreatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, invitation.Id.Value, companyId));

        return invitation;
    }

    /// <summary>
    /// Aceptación de la invitación (Doc 04 §5.1): para un GlobalUser existente NO
    /// pide contraseña ni duplica cuenta; la membresía la crea el handler con el
    /// UserId existente. Solo utilizable en estado Pending y antes de ExpiresAt.
    /// </summary>
    public void Accept(Guid acceptedByUserId, DateTimeOffset occurredAtUtc)
    {
        if (Status != InvitationStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Solo una invitación Pending puede aceptarse. Estado actual: {Status}.");
        }

        if (occurredAtUtc >= ExpiresAt)
        {
            throw new InvalidOperationException("La invitación está expirada (Doc 04 §5.1).");
        }

        Status = InvitationStatus.Accepted;
        AcceptedByUserId = acceptedByUserId;
        ResolvedAt = occurredAtUtc;

        AddDomainEvent(new InvitationAcceptedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, CompanyId, acceptedByUserId));
    }

    /// <summary>Cancelación por el Company Administrator (Doc 04 §5.1). No es utilizable después.</summary>
    public void Cancel(DateTimeOffset occurredAtUtc)
    {
        if (Status != InvitationStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Solo una invitación Pending puede cancelarse. Estado actual: {Status}.");
        }

        Status = InvitationStatus.Cancelled;
        ResolvedAt = occurredAtUtc;
    }

    /// <summary>Expiración marcada por el Worker (Doc 04 §5.1).</summary>
    public void Expire(DateTimeOffset occurredAtUtc)
    {
        if (Status != InvitationStatus.Pending)
        {
            return;
        }

        Status = InvitationStatus.Expired;
        ResolvedAt = occurredAtUtc;
    }
}
