using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>Se registró un nuevo Principal Global (Doc 04 §2.1). Sin PII en el payload.</summary>
public sealed record UserRegisteredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId) : IDomainEvent;

/// <summary>Se enroló un factor MFA en el Principal Global (Doc 04 §3.1).</summary>
public sealed record MfaFactorEnrolledDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    string FactorType) : IDomainEvent;

/// <summary>Se creó una membresía empresa-usuario (Doc 04 §2.1).</summary>
public sealed record MembershipCreatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    Guid CompanyId,
    Guid MembershipId) : IDomainEvent;

/// <summary>Se suspendió una membresía (dispara MembershipSuspended en el Outbox, Doc 04 §5.4).</summary>
public sealed record MembershipSuspendedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    Guid CompanyId,
    Guid MembershipId,
    string Reason) : IDomainEvent;

/// <summary>Se revocó una membresía definitivamente (Doc 04 §2.1).</summary>
public sealed record MembershipRevokedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    Guid CompanyId,
    Guid MembershipId,
    string Reason) : IDomainEvent;

/// <summary>Se desactivó el Principal Global: revoca sesiones y membresías (Doc 04 §2.1, §6.6).</summary>
public sealed record UserDeactivatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    string Reason) : IDomainEvent;

/// <summary>
/// Se ejecutó el Crypto-Shredding: la clave individual del usuario fue destruida
/// y la PII cifrada quedó irrecuperable (Doc 04 §2.2, constitution §16.2).
/// </summary>
public sealed record UserCryptoShreddedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId) : IDomainEvent;

/// <summary>Se creó una invitación Pending (Doc 04 §5.1). Sin PII: solo identificadores.</summary>
public sealed record InvitationCreatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid InvitationId,
    Guid CompanyId) : IDomainEvent;

/// <summary>Se aceptó una invitación (Doc 04 §5.1).</summary>
public sealed record InvitationAcceptedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid InvitationId,
    Guid CompanyId,
    Guid UserId) : IDomainEvent;

/// <summary>Se revocó una sesión base global (Doc 04 §4.3): logout, robo de token, desactivación o revocación administrativa. Dispara SessionRevoked (Push Revocation, Doc 04 §5.4).</summary>
public sealed record SessionRevokedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId,
    Guid SessionId,
    string Reason) : IDomainEvent;

/// <summary>Se restableció la contraseña: todas las sesiones activas quedaron revocadas (Doc 04 §5.2).</summary>
public sealed record PasswordChangedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid UserId) : IDomainEvent;
