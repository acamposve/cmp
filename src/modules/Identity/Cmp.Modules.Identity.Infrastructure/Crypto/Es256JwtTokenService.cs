using System.Security.Cryptography;
using Cmp.Modules.Identity.Application;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Rutas de las claves de firma JWT ES256 en el Secret Manager (Doc 04 §4.2).
/// </summary>
public static class JwtSigningKeyPaths
{
    /// <summary>Clave privada ECDSA P-256 de la clave de firma identificada por kid.</summary>
    public static string PrivateKey(string kid) => $"cmp/identity/jwt-signing/{kid}";

    /// <summary>Identificador (kid) de la clave activa de firma.</summary>
    public const string ActiveKeyId = "cmp/identity/jwt-signing/active-kid";

    /// <summary>kid retirado pendiente de publicación hasta expirar tokens (rotación sin downtime).</summary>
    public const string RetiredKeyId = "cmp/identity/jwt-signing/retired-kid";

    /// <summary>Fecha de retiro de la clave anterior (≥ expiración máxima de tokens + margen).</summary>
    public const string RetiredUntil = "cmp/identity/jwt-signing/retired-until";
}

/// <summary>
/// Gestor de claves de firma ES256 con rotación sin downtime (Doc 04 §4.2):
/// la clave nueva se publica en JWKS ANTES de firmar con ella; la anterior
/// permanece publicada hasta que todos los tokens firmados con ella expiren
/// (15 min + margen). Claves privadas en Secret Manager (PKCS#8).
/// </summary>
public sealed class Es256SigningKeyManager(ISecretVault vault) : IJwtSigningKeyManager
{
    /// <summary>Margen de publicación de la clave retirada: 20 min ≥ 15 min (token máximo) + margen.</summary>
    private static readonly TimeSpan RetiredKeyLifetime = TimeSpan.FromMinutes(20);

    public async Task EnsureSigningKeysAsync(CancellationToken ct = default)
    {
        var activeKid = await vault.GetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, ct);
        if (activeKid is not null)
        {
            return;
        }

        await CreateAndActivateKeyAsync(ct);
    }

    public async Task<string> RotateSigningKeyAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var currentKid = await vault.GetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, ct)
            ?? throw new InvalidOperationException("No existe clave de firma activa: llame a EnsureSigningKeysAsync primero.");

        // La clave actual pasa a retirada: sigue publicada en JWKS hasta que
        // todos los tokens firmados con ella expiren (Doc 04 §4.2).
        var retiredUntil = nowUtc.Add(RetiredKeyLifetime);
        await vault.SetSecretAsync(JwtSigningKeyPaths.RetiredKeyId, currentKid, ct);
        await vault.SetSecretAsync(
            JwtSigningKeyPaths.RetiredUntil,
            System.Text.Encoding.UTF8.GetBytes(retiredUntil.ToString("O")),
            ct);

        // Crea la nueva clave activa y devuelve su kid (Doc 04 §4.2).
        var newKid = $"sig-{Guid.CreateVersion7():N}";
        using var newEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pkcs8 = newEcdsa.ExportPkcs8PrivateKey().ToArray();
        await vault.SetSecretAsync(JwtSigningKeyPaths.PrivateKey(newKid), pkcs8, ct);
        await vault.SetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, System.Text.Encoding.UTF8.GetBytes(newKid), ct);
        return newKid;
    }

    public async Task<string> GetActiveKeyIdAsync(CancellationToken ct = default)
    {
        var kid = await vault.GetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, ct)
            ?? throw new InvalidOperationException("No hay clave de firma activa: llame a EnsureSigningKeysAsync.");
        return System.Text.Encoding.UTF8.GetString(kid);
    }

    private async Task CreateAndActivateKeyAsync(CancellationToken ct)
    {
        var kid = $"sig-{Guid.CreateVersion7():N}";
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pkcs8 = ecdsa.ExportPkcs8PrivateKey().ToArray();
        await vault.SetSecretAsync(JwtSigningKeyPaths.PrivateKey(kid), pkcs8, ct);
        await vault.SetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, System.Text.Encoding.UTF8.GetBytes(kid), ct);
    }
}

/// <summary>
/// Emisión de JWT ES256 (Doc 04 §4.1): Access Tokens contextuales con claims
/// exactos (sub, company_id, membership_id, role, amr, jti, iss, aud, exp, iat)
/// y token restringido mfa_enrollment (TTL ≤ 5 min, un solo propósito). Cero PII.
/// </summary>
public sealed class Es256JwtTokenService(
    ISecretVault vault,
    IJwtSigningKeyManager keyManager,
    string issuer,
    string audience,
    int accessTokenMinutes = 10) : IJwtTokenService
{
    public ContextualAccessToken IssueContextualToken(ContextualTokenRequest request)
    {
        var minutes = request.AccessTokenMinutes == 0 ? accessTokenMinutes : request.AccessTokenMinutes;
        if (minutes is < 5 or > 15)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "La duración del access token debe estar entre 5 y 15 minutos (constitution §11.7).");
        }

        var keyId = keyManager.GetActiveKeyIdAsync().GetAwaiter().GetResult();
        var ecdsa = LoadPrivateKeyAsync(keyId).GetAwaiter().GetResult();
        var securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = keyId };

        var claims = new Dictionary<string, object>
        {
            ["sub"] = request.UserId.ToString(),
            ["jti"] = Guid.CreateVersion7().ToString(),
            ["role"] = request.Role,
            ["amr"] = request.Amr,
            ["session_id"] = request.SessionId.ToString()
        };

        if (request.CompanyId is { } companyId)
        {
            claims["company_id"] = companyId.ToString();
            claims["membership_id"] = request.MembershipId?.ToString()
                ?? throw new ArgumentException("El contexto de empresa exige membership_id.", nameof(request));
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = request.IssuedAtUtc.UtcDateTime,
            Expires = request.IssuedAtUtc.AddMinutes(minutes).UtcDateTime,
            SigningCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256),
            Claims = claims
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new ContextualAccessToken(token, keyId, request.IssuedAtUtc.AddMinutes(minutes));
    }

    public MfaEnrollmentToken IssueMfaEnrollmentToken(Guid userId, DateTimeOffset nowUtc)
    {
        var keyId = keyManager.GetActiveKeyIdAsync().GetAwaiter().GetResult();
        var ecdsa = LoadPrivateKeyAsync(keyId).GetAwaiter().GetResult();
        var securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = keyId };

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = nowUtc.UtcDateTime,
            Expires = nowUtc.AddMinutes(5).UtcDateTime,
            SigningCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId.ToString(),
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["scope"] = RestrictedTokenScopes.MfaEnrollment
            }
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new MfaEnrollmentToken(token, nowUtc.AddMinutes(5));
    }

    /// <summary>
    /// W4-T7b: token restringido mfa_challenge (Doc 04 §6.4): TTL 5 min, ligado a
    /// la sesión del desafío; sin role ni company_id. Solo lo acepta /mfa/verify.
    /// </summary>
    public MfaEnrollmentToken IssueMfaChallengeToken(Guid userId, Guid sessionId, DateTimeOffset nowUtc)
    {
        var keyId = keyManager.GetActiveKeyIdAsync().GetAwaiter().GetResult();
        var ecdsa = LoadPrivateKeyAsync(keyId).GetAwaiter().GetResult();
        var securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = keyId };

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = nowUtc.UtcDateTime,
            Expires = nowUtc.AddMinutes(5).UtcDateTime,
            SigningCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId.ToString(),
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["session_id"] = sessionId.ToString(),
                ["scope"] = RestrictedTokenScopes.MfaChallenge
            }
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new MfaEnrollmentToken(token, nowUtc.AddMinutes(5));
    }

    private async Task<ECDsa> LoadPrivateKeyAsync(string kid, CancellationToken ct = default)
    {
        var pkcs8 = await vault.GetSecretAsync(JwtSigningKeyPaths.PrivateKey(kid), ct)
            ?? throw new CryptographicException($"La clave de firma '{kid}' no existe en el Secret Manager.");
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8, out _);
        return ecdsa;
    }
}

/// <summary>
/// Proveedor del JWKS (Doc 04 §4.2): publica las claves públicas vigentes
/// (activa + retirada hasta su fecha de retiro) en formato RFC 7517 para
/// <c>/.well-known/jwks.json</c>. Los productos validan por kid.
/// </summary>
public sealed class Es256JwksProvider(ISecretVault vault) : IJwksProvider
{
    public async Task<string> GetJwksJsonAsync(CancellationToken ct = default)
    {
        var keys = new List<Dictionary<string, string>>();

        var activeKid = await vault.GetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, ct);
        if (activeKid is not null)
        {
            keys.Add(await BuildPublicJwkAsync(System.Text.Encoding.UTF8.GetString(activeKid), ct));
        }

        // La clave retirada sigue publicada hasta que expiran los tokens firmados
        // con ella (rotación sin downtime, Doc 04 §4.2).
        var retiredKid = await vault.GetSecretAsync(JwtSigningKeyPaths.RetiredKeyId, ct);
        var retiredUntilRaw = await vault.GetSecretAsync(JwtSigningKeyPaths.RetiredUntil, ct);
        if (retiredKid is not null
            && DateTimeOffset.TryParse(System.Text.Encoding.UTF8.GetString(retiredUntilRaw!), out var retiredUntil)
            && DateTimeOffset.UtcNow < retiredUntil)
        {
            keys.Add(await BuildPublicJwkAsync(System.Text.Encoding.UTF8.GetString(retiredKid), ct));
        }

        return System.Text.Json.JsonSerializer.Serialize(new { keys });
    }

    private async Task<Dictionary<string, string>> BuildPublicJwkAsync(string kid, CancellationToken ct)
    {
        var pkcs8 = await vault.GetSecretAsync(JwtSigningKeyPaths.PrivateKey(kid), ct)
            ?? throw new CryptographicException($"La clave de firma '{kid}' no existe en el Secret Manager.");
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8, out _);
        var parameters = ecdsa.ExportParameters(false);

        return new Dictionary<string, string>
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["kid"] = kid,
            ["use"] = "sig",
            ["alg"] = "ES256",
            ["x"] = Base64UrlEncoder.Encode(parameters.Q.X!),
            ["y"] = Base64UrlEncoder.Encode(parameters.Q.Y!)
        };
    }
}
