using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application;

/// <summary>W4-T7b: miembros activos de una empresa (vista Usuarios, Doc 16 §4.3).</summary>
public sealed record ListCompanyMembersQuery(Guid CompanyId) : IQuery<IReadOnlyList<CompanyMemberResponse>>;

/// <summary>
/// W4-T7b: fila de la vista Usuarios (contrato CompanyMember). El nombre visible
/// se descifra en memoria, como en el perfil (Doc 04 §6.2); jamás se registra.
/// Sin email: la vista no lo necesita (minimización, constitution §14).
/// </summary>
public sealed record CompanyMemberResponse(
    Guid Id,
    Guid UserId,
    Guid CompanyId,
    string? DisplayName,
    string Role,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>
/// W4-T7b: lista los miembros activos con su rol (claim role, Doc 05 §3). La
/// autorización de tenant la aplica el endpoint; RLS filtra las membresías.
/// </summary>
public sealed class ListCompanyMembersQueryHandler(
    IGlobalUserRepository users,
    IUserKeyManager userKeyManager,
    IPiiEncryptor piiEncryptor,
    IContextRoleResolver roleResolver)
    : IQueryHandler<ListCompanyMembersQuery, IReadOnlyList<CompanyMemberResponse>>
{
    public async Task<Result<IReadOnlyList<CompanyMemberResponse>>> Handle(
        ListCompanyMembersQuery query, CancellationToken cancellationToken)
    {
        var memberships = await users.ListActiveMembersAsync(query.CompanyId, cancellationToken);
        var result = new List<CompanyMemberResponse>(memberships.Count);

        foreach (var membership in memberships)
        {
            var user = await users.GetByIdAsync(membership.UserId, cancellationToken);
            var role = await roleResolver.ResolveMembershipRoleAsync(membership.Id.Value, query.CompanyId, cancellationToken);
            result.Add(new CompanyMemberResponse(
                membership.Id.Value,
                membership.UserId.Value,
                membership.CompanyId,
                user is null ? null : await DecryptDisplayNameAsync(user, cancellationToken),
                role,
                membership.Status.ToString(),
                membership.CreatedAt));
        }

        return Result.Success<IReadOnlyList<CompanyMemberResponse>>(result);
    }

    private async Task<string?> DecryptDisplayNameAsync(GlobalUser user, CancellationToken ct)
    {
        // Tumba tras Crypto-Shredding: sin clave ni ciphertext, el nombre es irrecuperable.
        if (user.DisplayNameCiphertext is null || user.EmailKeyId is null)
        {
            return null;
        }

        var key = await userKeyManager.GetKeyAsync(user.EmailKeyId, ct);
        return System.Text.Encoding.UTF8.GetString(piiEncryptor.Decrypt(user.DisplayNameCiphertext, key));
    }
}
