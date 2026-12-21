using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.PublicApi;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Implementación del contrato interno de Privacy (Doc 13 §4): orquesta el
/// Crypto-Shredding delegando en el comando interno del módulo. La destrucción de
/// claves es irreversible y jamás toca cmp_audit (Doc 04 §2.2).
/// </summary>
public sealed class IdentityPrivacyApi(
    IGlobalUserRepository users,
    IUserKeyManager userKeyManager) : IIdentityPrivacyApi
{
    public async Task<bool> ExecuteCryptoShreddingAsync(Guid userId, CancellationToken ct = default)
    {
        var result = await ExecuteWithEvidenceAsync(userId, ct);
        return result.Executed;
    }

    public async Task<CryptoShreddingResult> ExecuteWithEvidenceAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        if (user is null || user.Status != UserStatus.Deactivated)
        {
            return new CryptoShreddingResult(false, 0);
        }

        // 1. Destrucción irreversible de la clave individual (Doc 04 §2.2).
        // Idempotente: si los key_id ya son NULL (shredding previo), no hay nada que destruir.
        var keysDestroyed = 0;
        if (user.EmailKeyId is not null || user.DisplayNameKeyId is not null)
        {
            await userKeyManager.DestroyUserKeysAsync(
                user.Id.Value, user.EmailKeyId ?? string.Empty, user.DisplayNameKeyId ?? string.Empty, ct);
            keysDestroyed = (user.EmailKeyId is not null ? 1 : 0) + (user.DisplayNameKeyId is not null ? 1 : 0);
        }

        // 2. Purga de columnas cifradas y factores MFA en el agregado.
        user.ExecuteCryptoShredding(DateTimeOffset.UtcNow);
        await users.UpdateAsync(user, ct);

        return new CryptoShreddingResult(true, keysDestroyed);
    }

    public async Task<bool> IsCryptoShreddedAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        return user is not null && user.CryptoShreddedAt is not null;
    }

    public async Task<bool> IsSoleActiveRepresentativeAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        if (user is null)
        {
            return false;
        }

        // Bloqueo legal automático (Doc 13 §4.2): el titular es el único miembro
        // Active de alguna empresa; la ejecución queda pendiente hasta que la
        // empresa designe otro representante o se disuelva.
        foreach (var membership in user.Memberships.Where(m => m.Status == MembershipStatus.Active))
        {
            var activeMembers = await users.CountActiveMembersAsync(membership.CompanyId, ct);
            if (activeMembers <= 1)
            {
                return true;
            }
        }

        return false;
    }
}
