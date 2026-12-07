using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>Estado de un factor MFA enrolado (Doc 04 §6.4).</summary>
public enum MfaFactorStatus
{
    /// <summary>Factor enrolado y verificado, utilizable en desafíos MFA.</summary>
    Active = 1,

    /// <summary>Revocado (p. ej. reemplazo del dispositivo TOTP).</summary>
    Revoked = 2
}

/// <summary>
/// Factor MFA enrolado en el Principal Global (Doc 04 §2.1). El secreto del
/// factor (semilla TOTP, credencial WebAuthn) se persiste cifrado con la clave
/// individual del usuario: el Crypto-Shredding lo elimina (Doc 04 §2.2).
/// </summary>
public sealed class UserMfaFactor : Entity<MfaFactorId>
{
    public UserId UserId { get; private set; }

    public MfaFactorType Type { get; private set; }

    /// <summary>Secreto del factor cifrado AES-256-GCM con la clave individual del usuario.</summary>
    public byte[] SecretCiphertext { get; private set; }

    public MfaFactorStatus Status { get; private set; }

    public DateTimeOffset EnrolledAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private UserMfaFactor()
        : base(default)
    {
        UserId = default;
        SecretCiphertext = [];
    }

    internal UserMfaFactor(MfaFactorId id, UserId userId, MfaFactorType type, byte[] secretCiphertext)
        : base(id)
    {
        if (secretCiphertext is null || secretCiphertext.Length == 0)
        {
            throw new ArgumentException("El secreto cifrado del factor es obligatorio.", nameof(secretCiphertext));
        }

        UserId = userId;
        Type = type;
        SecretCiphertext = secretCiphertext;
        Status = MfaFactorStatus.Active;
        EnrolledAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Revoca el factor (p. ej. pérdida del dispositivo autenticador).</summary>
    public void Revoke(DateTimeOffset occurredAtUtc)
    {
        if (Status == MfaFactorStatus.Revoked)
        {
            return;
        }

        Status = MfaFactorStatus.Revoked;
        RevokedAt = occurredAtUtc;
    }
}
