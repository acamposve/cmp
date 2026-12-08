using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Agregado raíz del Principal Global de Identidad (Doc 04 §2.1). Identidad única
/// en toda la plataforma: NO lleva CompanyId propio (no es ITenantEntity); el
/// aislamiento multi-tenant ocurre en las membresías (Doc 02 §3.2).
/// La PII (email, nombre visible) se persiste cifrada con AES-256-GCM usando una
/// clave individual por usuario custodiada en Secret Manager; la búsqueda se hace
/// por email_hash (HMAC-SHA256 con pepper). El borrado criptográfico destruye la
/// clave individual dejando la PII irrecuperable (Doc 04 §2.2).
/// </summary>
public sealed class GlobalUser : AggregateRoot<UserId>
{
    private readonly List<UserMfaFactor> _mfaFactors = [];
    private readonly List<CompanyMembership> _memberships = [];
    private readonly List<UserSession> _sessions = [];

    /// <summary>HMAC-SHA256(email normalizado, pepper) — determinista, sin PII (Doc 04 §2.2).</summary>
    public byte[] EmailHash { get; private set; } = null!;

    /// <summary>Email cifrado AES-256-GCM con la clave individual del usuario.</summary>
    public byte[]? EmailCiphertext { get; private set; }

    /// <summary>Referencia a la clave individual en el Secret Manager (la BD nunca guarda la clave).
    /// NULL tras Crypto-Shredding: la clave fue destruida y es irrecuperable (Doc 04 §2.2).</summary>
    public string? EmailKeyId { get; private set; }

    /// <summary>Nombre visible cifrado AES-256-GCM con la misma clave individual.</summary>
    public byte[]? DisplayNameCiphertext { get; private set; }

    public string? DisplayNameKeyId { get; private set; }

    /// <summary>Hash Argon2id codificado PHC (Doc 04 §2.3).</summary>
    public PasswordHash PasswordHash { get; private set; } = null!;

    public UserStatus Status { get; private set; }

    public MfaEnrollmentState MfaEnrollmentState { get; private set; }

    public DateTimeOffset RegisteredAt { get; private set; }

    public DateTimeOffset? DeactivatedAt { get; private set; }

    public DateTimeOffset? CryptoShreddedAt { get; private set; }

    public IReadOnlyCollection<UserMfaFactor> MfaFactors => _mfaFactors.AsReadOnly();

    public IReadOnlyCollection<CompanyMembership> Memberships => _memberships.AsReadOnly();

    public IReadOnlyCollection<UserSession> Sessions => _sessions.AsReadOnly();

    private GlobalUser(UserId id) : base(id)
    {
    }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private GlobalUser()
        : base(default)
    {
        EmailHash = [];
        PasswordHash = null!;
    }

    /// <summary>
    /// Única vía de creación del Principal Global (Doc 04 §2.1). Recibe la PII ya
    /// cifrada y hasheada por la capa de aplicación (el dominio no conoce claves).
    /// </summary>
    public static GlobalUser Register(
        UserId userId,
        byte[] emailHash,
        byte[] emailCiphertext,
        string emailKeyId,
        byte[]? displayNameCiphertext,
        string displayNameKeyId,
        PasswordHash passwordHash,
        DateTimeOffset occurredAtUtc)
    {
        if (emailHash.Length != 32)
        {
            throw new ArgumentException("El email_hash debe ser HMAC-SHA256 (32 bytes).", nameof(emailHash));
        }

        if (emailCiphertext is null || emailCiphertext.Length == 0)
        {
            throw new ArgumentException("El email cifrado es obligatorio.", nameof(emailCiphertext));
        }

        if (string.IsNullOrWhiteSpace(emailKeyId))
        {
            throw new ArgumentException("La referencia de clave individual es obligatoria.", nameof(emailKeyId));
        }

        var user = new GlobalUser(userId)
        {
            EmailHash = emailHash,
            EmailCiphertext = emailCiphertext,
            EmailKeyId = emailKeyId,
            DisplayNameCiphertext = displayNameCiphertext,
            DisplayNameKeyId = displayNameKeyId,
            PasswordHash = passwordHash,
            Status = UserStatus.Active,
            MfaEnrollmentState = MfaEnrollmentState.None,
            RegisteredAt = occurredAtUtc
        };

        user.AddDomainEvent(new UserRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, user.Id.Value));

        return user;
    }

    /// <summary>Agrega una membresía Active hacia una empresa (referencia lógica, sin FK física).</summary>
    public CompanyMembership AddMembership(Guid companyId, DateTimeOffset occurredAtUtc)
    {
        if (Status != UserStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo un usuario Active puede agregar membresías. Estado actual: {Status}.");
        }

        if (_memberships.Any(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active))
        {
            throw new InvalidOperationException(
                "El usuario ya tiene una membresía Active en esa empresa.");
        }

        var membership = new CompanyMembership(MembershipId.New(), Id, companyId);
        _memberships.Add(membership);

        AddDomainEvent(new MembershipCreatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, companyId, membership.Id.Value));

        return membership;
    }

    /// <summary>Suspende una membresía Active (mora, incidente o decisión administrativa).</summary>
    public void SuspendMembership(MembershipId membershipId, string reason, DateTimeOffset occurredAtUtc)
    {
        var membership = RequireMembership(membershipId);
        membership.Suspend(reason, occurredAtUtc);

        AddDomainEvent(new MembershipSuspendedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, membership.CompanyId, membership.Id.Value, reason.Trim()));
    }

    /// <summary>Revoca definitivamente una membresía (Doc 04 §2.1). Idempotente.</summary>
    public void RevokeMembership(MembershipId membershipId, string reason, DateTimeOffset occurredAtUtc)
    {
        var membership = RequireMembership(membershipId);
        var wasAlreadyRevoked = membership.Status == MembershipStatus.Revoked;

        membership.Revoke(reason, occurredAtUtc);

        // Evento solo si la revocación cambió el estado (idempotencia).
        if (!wasAlreadyRevoked)
        {
            AddDomainEvent(new MembershipRevokedDomainEvent(
                Guid.CreateVersion7(), occurredAtUtc, Id.Value, membership.CompanyId, membership.Id.Value, reason.Trim()));
        }
    }

    /// <summary>Enrola un factor MFA (Doc 04 §3.1). La inscripción pertenece al GlobalUser.</summary>
    public void EnrollMfaFactor(MfaFactorType factorType, byte[] secretCiphertext, DateTimeOffset occurredAtUtc)
    {
        if (Status != UserStatus.Active)
        {
            throw new InvalidOperationException("Solo un usuario Active puede enrolar factores MFA.");
        }

        if (_mfaFactors.Any(f => f.Type == factorType && f.Status == MfaFactorStatus.Active))
        {
            throw new InvalidOperationException($"Ya existe un factor {factorType} activo para este usuario.");
        }

        _mfaFactors.Add(new UserMfaFactor(MfaFactorId.New(), Id, factorType, secretCiphertext));
        RecalculateMfaEnrollmentState();

        AddDomainEvent(new MfaFactorEnrolledDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, factorType.ToString()));
    }

    /// <summary>
    /// Desactivación lógica de la cuenta (Doc 04 §2.1, §6.6): revoca todas las
    /// sesiones activas y revoca las membresías; idempotente si ya está Deactivated.
    /// </summary>
    public void Deactivate(string reason, DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de desactivación es obligatorio.", nameof(reason));
        }

        if (Status == UserStatus.Deactivated)
        {
            return; // Idempotente: la baja lógica ya se ejecutó.
        }

        Status = UserStatus.Deactivated;
        DeactivatedAt = occurredAtUtc;

        foreach (var session in _sessions.Where(s => s.RevokedAt is null))
        {
            session.Revoke(occurredAtUtc);
        }

        foreach (var membership in _memberships.Where(m => m.Status != MembershipStatus.Revoked))
        {
            membership.Revoke(reason, occurredAtUtc);
        }

        AddDomainEvent(new UserDeactivatedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value, reason.Trim()));
    }

    /// <summary>
    /// Crypto-Shredding (Doc 04 §2.2, constitution §16.2): purga las columnas
    /// cifradas y los factores MFA, conservando el email_hash como tumba para
    /// prevenir re-registro. La destrucción de la clave individual en el Secret
    /// Manager la orquesta la capa de aplicación (IUserKeyManager); este método
    /// materializa el efecto en el agregado. Irreversible.
    /// </summary>
    public void ExecuteCryptoShredding(DateTimeOffset occurredAtUtc)
    {
        if (Status != UserStatus.Deactivated)
        {
            throw new InvalidOperationException(
                "El Crypto-Shredding exige que el usuario esté Deactivated (Doc 04 §2.2).");
        }

        if (CryptoShreddedAt is not null)
        {
            return; // Idempotente: el shredding ya se ejecutó.
        }

        EmailCiphertext = null;
        DisplayNameCiphertext = null;
        EmailKeyId = null;
        DisplayNameKeyId = null;
        _mfaFactors.Clear();
        CryptoShreddedAt = occurredAtUtc;

        AddDomainEvent(new UserCryptoShreddedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value));
    }

    /// <summary>Abre una sesión base global (Doc 04 §4.3).</summary>
    public UserSession OpenSession(DateTimeOffset occurredAtUtc)
    {
        if (Status != UserStatus.Active)
        {
            throw new InvalidOperationException("Solo un usuario Active puede abrir sesiones.");
        }

        var session = new UserSession(SessionId.New(), Id, occurredAtUtc);
        _sessions.Add(session);
        return session;
    }

    /// <summary>
    /// Restablece la contraseña (Doc 04 §5.2): reemplaza el hash Argon2id y
    /// revoca TODAS las sesiones activas del usuario (invalidación total).
    /// </summary>
    public void ChangePassword(PasswordHash newPasswordHash, DateTimeOffset occurredAtUtc)
    {
        if (Status != UserStatus.Active)
        {
            throw new InvalidOperationException("Solo un usuario Active puede restablecer su contraseña.");
        }

        PasswordHash = newPasswordHash ?? throw new ArgumentException("El nuevo hash de contraseña es obligatorio.", nameof(newPasswordHash));

        RevokeAllSessions("PasswordChanged", occurredAtUtc);

        AddDomainEvent(new PasswordChangedDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, Id.Value));
    }

    /// <summary>Revoca una sesión propia (logout, Doc 04 §4.3). Idempotente.</summary>
    public void RevokeSession(SessionId sessionId, string reason, DateTimeOffset occurredAtUtc)
    {
        var session = _sessions.FirstOrDefault(s => s.Id == sessionId)
            ?? throw new InvalidOperationException("La sesión no pertenece a este usuario.");

        var wasActive = session.IsActive;
        session.Revoke(occurredAtUtc);

        if (wasActive)
        {
            AddDomainEvent(new SessionRevokedDomainEvent(
                Guid.CreateVersion7(), occurredAtUtc, Id.Value, sessionId.Value, reason));
        }
    }

    /// <summary>Revoca todas las sesiones activas (robo de token, cambio de contraseña, Doc 04 §3.3/§5.2).</summary>
    public void RevokeAllSessions(string reason, DateTimeOffset occurredAtUtc)
    {
        foreach (var session in _sessions.Where(s => s.RevokedAt is null))
        {
            session.Revoke(occurredAtUtc);
            AddDomainEvent(new SessionRevokedDomainEvent(
                Guid.CreateVersion7(), occurredAtUtc, Id.Value, session.Id.Value, reason));
        }
    }

    private void RecalculateMfaEnrollmentState()
    {
        var hasStrongFactor = _mfaFactors.Any(f =>
            f.Status == MfaFactorStatus.Active && f.Type is MfaFactorType.Totp or MfaFactorType.WebAuthn);

        MfaEnrollmentState = hasStrongFactor
            ? MfaEnrollmentState.Complete
            : _mfaFactors.Any(f => f.Status == MfaFactorStatus.Active)
                ? MfaEnrollmentState.Partial
                : MfaEnrollmentState.None;
    }

    private CompanyMembership RequireMembership(MembershipId membershipId)
        => _memberships.FirstOrDefault(m => m.Id == membershipId)
           ?? throw new InvalidOperationException($"La membresía {membershipId} no pertenece a este usuario.");
}
