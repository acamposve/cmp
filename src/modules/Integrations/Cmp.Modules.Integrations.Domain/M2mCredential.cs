using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Integrations.Domain;

/// <summary>
/// Agregado M2mCredential (Doc 09 §2.1): credencial de producto satélite para el
/// Modo 2/3 de autenticación (Doc 09 §4). El <c>ClientId</c> es el identificador
/// público ESTABLE: nunca cambia durante la rotación de secretos (Doc 09 §3.3).
/// El secreto en claro NUNCA se persiste: solo sus hashes HMAC-SHA256 con pepper.
/// </summary>
public sealed class M2mCredential : AggregateRoot<CredentialId>
{
    /// <summary>Producto satélite dueño de la credencial (referencia lógica, Doc 02 R8).</summary>
    public Guid ProductId { get; private set; }

    /// <summary>Identificador público único y estable (ux_m2m_credentials_client_id).</summary>
    public string ClientId { get; private set; } = string.Empty;

    /// <summary>Hash HMAC-SHA256 con pepper del secreto ACTIVO (Doc 09 §3.2).</summary>
    public byte[] SecretHash { get; private set; } = [];

    /// <summary>Hash del secreto ANTERIOR durante la ventana de coexistencia; null fuera de ella.</summary>
    public byte[]? RotatedSecretHash { get; private set; }

    /// <summary>Copia del techo de capacidades aprobadas al emitir/rotar la credencial.</summary>
    public IReadOnlyList<string> ApprovedCapabilities => _approvedCapabilities;

    private readonly List<string> _approvedCapabilities = [];

    public M2mCredentialStatus Status { get; private set; }

    /// <summary>Vencimiento opcional para credenciales temporales (Doc 09 §3.3 regla 5).</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Fin de la ventana de coexistencia del secreto anterior en rotación.</summary>
    public DateTimeOffset? GraceRotationEndsAt { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public string? RevokedReason { get; private set; }

    private M2mCredential(CredentialId id) : base(id)
    {
    }

    /// <summary>
    /// Crea la credencial con su primer secreto (Doc 09 §3.1): el secreto en claro
    /// se devuelve una sola vez por el servicio de aplicación; aquí solo llega el
    /// hash con pepper. El ClientId se genera una sola vez, al crear la credencial.
    /// </summary>
    public static M2mCredential Create(
        Guid productId,
        string clientId,
        byte[] secretHash,
        IReadOnlyList<string> approvedCapabilities,
        DateTimeOffset? expiresAt,
        DateTimeOffset nowUtc)
    {
        if (productId == Guid.Empty)
        {
            throw new ArgumentException("El producto es obligatorio (Doc 02 R8).", nameof(productId));
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("El ClientId es obligatorio.", nameof(clientId));
        }

        ValidateHash(secretHash);

        var credential = new M2mCredential(CredentialId.New())
        {
            ProductId = productId,
            ClientId = clientId.Trim(),
            SecretHash = secretHash,
            Status = M2mCredentialStatus.Active,
            ExpiresAt = expiresAt,
            CreatedAt = nowUtc,
        };
        credential._approvedCapabilities.AddRange(approvedCapabilities);

        return credential;
    }

    /// <summary>
    /// Rotación sin downtime (Doc 09 §3.3): el ClientId NO cambia; el hash del
    /// secreto activo pasa a RotatedSecretHash (válido hasta graceEndsAt) y el
    /// nuevo secreto es válido de inmediato. Re-rotar dentro de la ventana
    /// reinicia la gracia y PURGA el secreto anterior (máximo dos secretos
    /// simultáneos, Doc 09 §3.3 regla 4).
    /// </summary>
    public void StartRotation(byte[] newSecretHash, DateTimeOffset graceEndsAt, DateTimeOffset nowUtc)
    {
        if (Status is M2mCredentialStatus.Revoked or M2mCredentialStatus.Expired)
        {
            throw new InvalidOperationException(
                $"Solo una credencial Active puede rotarse. Estado actual: {Status} (Doc 09 §2.3).");
        }

        ValidateHash(newSecretHash);

        // Purga del secreto anterior si se re-rota dentro de la ventana (regla 4).
        RotatedSecretHash = SecretHash;
        SecretHash = newSecretHash;
        GraceRotationEndsAt = graceEndsAt;
        Status = M2mCredentialStatus.Active;
        _ = nowUtc;
    }

    /// <summary>
    /// Revocación inmediata (Doc 09 §3.3 regla 3): invalida AMBOS secretos, no
    /// respeta la ventana de gracia y es irreversible. Auditoría reforzada (Doc 14).
    /// </summary>
    public void Revoke(string reason, DateTimeOffset nowUtc)
    {
        if (Status == M2mCredentialStatus.Revoked)
        {
            throw new InvalidOperationException(
                "La credencial ya está Revoked (irreversible, Doc 09 §2.3).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la revocación es obligatorio.", nameof(reason));
        }

        Status = M2mCredentialStatus.Revoked;
        RevokedAt = nowUtc;
        RevokedReason = reason.Trim();
        RotatedSecretHash = null;
        GraceRotationEndsAt = null;
    }

    /// <summary>
    /// Fin de la ventana de gracia (invocado por el CredentialRotationSweeper,
    /// Doc 09 §3.3 regla 2): el secreto anterior deja de autenticar y se purga.
    /// </summary>
    public bool CompleteRotation(DateTimeOffset nowUtc)
    {
        if (Status == M2mCredentialStatus.Revoked)
        {
            return false;
        }

        if (GraceRotationEndsAt is null || nowUtc < GraceRotationEndsAt)
        {
            return false;
        }

        RotatedSecretHash = null;
        GraceRotationEndsAt = null;
        return true;
    }

    /// <summary>Marca la credencial como Expired al vencer expires_at (Doc 09 §3.3 regla 5).</summary>
    public bool Expire(DateTimeOffset nowUtc)
    {
        if (Status is M2mCredentialStatus.Revoked or M2mCredentialStatus.Expired)
        {
            return false;
        }

        if (ExpiresAt is null || nowUtc < ExpiresAt)
        {
            return false;
        }

        Status = M2mCredentialStatus.Expired;
        RotatedSecretHash = null;
        GraceRotationEndsAt = null;
        return true;
    }

    /// <summary>
    /// La credencial puede autenticar (Doc 09 §2.1): Active, dentro de vigencia y
    /// con al menos un secreto verificable. El estado Rotated describe al secreto
    /// anterior; la credencial sigue siendo usable mientras tenga secreto activo.
    /// </summary>
    public bool IsUsable(DateTimeOffset now) =>
        Status is M2mCredentialStatus.Active or M2mCredentialStatus.Rotated
        && (ExpiresAt is null || now < ExpiresAt)
        && SecretHash.Length > 0;

    /// <summary>El techo de capacidades M2M (Doc 09 §2.2): claves aprobadas del producto.</summary>
    public bool HasCapability(string capabilityKey) =>
        !string.IsNullOrWhiteSpace(capabilityKey) && _approvedCapabilities.Contains(capabilityKey);

    /// <summary>Reemplaza la copia local del techo de capacidades (sincronización con Products).</summary>
    public void ReplaceApprovedCapabilities(IReadOnlyList<string> capabilityKeys)
    {
        _approvedCapabilities.Clear();
        _approvedCapabilities.AddRange(capabilityKeys);
    }

    /// <summary>Verifica el secreto presentado contra ambos hashes en tiempo constante (Doc 09 §3.3).</summary>
    public bool MatchesSecret(byte[] hashedPresentedSecret, DateTimeOffset now)
    {
        if (hashedPresentedSecret.Length == 0)
        {
            return false;
        }

        if (IsUsable(now) && FixedTimeEquals(SecretHash, hashedPresentedSecret))
        {
            return true;
        }

        // Secreto anterior: autentica solo dentro de la ventana de gracia (Doc 09 §3.3).
        return RotatedSecretHash is not null
            && GraceRotationEndsAt is not null
            && now < GraceRotationEndsAt
            && FixedTimeEquals(RotatedSecretHash, hashedPresentedSecret);
    }

    private static void ValidateHash(byte[] hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        if (hash.Length != 32)
        {
            throw new ArgumentException(
                "El hash del secreto debe ser HMAC-SHA256 (32 bytes).", nameof(hash));
        }
    }

    private static bool FixedTimeEquals(byte[] left, byte[] right) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(left, right);

    private DateTimeOffset CreatedAt
    {
        get => CreatedAtUtc;
        set => CreatedAtUtc = value;
    }
}
