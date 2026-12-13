using System.Security.Cryptography;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.PublicApi;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Cmp.Modules.Licenses.Infrastructure;

/// <summary>
/// Firmante ES256 del Signed License Lease (constitution §11.7, Doc 07 §5.1):
/// JWS compacto (RFC 7515) con ECDSA P-256 y kid verificable en el JWKS (misma
/// familia de claves que los tokens, Doc 04 §4.2). TTL máximo de 72 horas desde
/// la emisión (Doc 07 §4.2). La clave privada se resuelve vía
/// <see cref="ILeaseSigningKeyProvider"/> (Secret Manager, composition root).
/// </summary>
public sealed class Es256LicenseLeaseSigner(ILeaseSigningKeyProvider keyProvider) : ILicenseLeaseSigner
{
    public async Task<SignedLicenseLeaseDto> SignAsync(SignedLeaseRequest request, CancellationToken ct = default)
    {
        var (keyId, pkcs8) = await keyProvider.GetActiveSigningKeyAsync(ct);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8, out _);
        var securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = keyId };

        var expiresAt = request.IssuedAtUtc.Add(SignedLeaseRequest.MaxTtl);
        var descriptor = new SecurityTokenDescriptor
        {
            IssuedAt = request.IssuedAtUtc.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.EcdsaSha256),
            Claims = new Dictionary<string, object>
            {
                // Claims exactos del Doc 07 §4.2.
                ["sub"] = request.LicenseId.ToString(),
                ["company_id"] = request.CompanyId.ToString(),
                ["product_id"] = request.ProductId.ToString(),
                ["subscription_id"] = request.SubscriptionId.ToString(),
                ["license_status"] = "Active",
                ["user_quota_limit"] = request.UserQuotaLimit,
                ["enabled_modules"] = request.EnabledModules,
                ["approved_capabilities"] = request.ApprovedCapabilities,
                ["jti"] = Guid.CreateVersion7().ToString(),
            },
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new SignedLicenseLeaseDto(token, keyId, request.IssuedAtUtc, expiresAt);
    }
}
