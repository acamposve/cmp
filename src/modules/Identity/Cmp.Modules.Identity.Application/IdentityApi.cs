using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.PublicApi;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Implementación del contrato público de solo lectura (Doc 04 §5.3). Sin PII:
/// solo identificadores y estados. Respeta el filtro de tenant en membresías.
/// </summary>
public sealed class IdentityApi(IGlobalUserRepository users) : IIdentityApi
{
    public async Task<IdentitySummaryDto?> GetByIdAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        if (user is null)
        {
            return null;
        }

        return new IdentitySummaryDto(
            user.Id.Value,
            user.Status.ToString(),
            user.MfaEnrollmentState.ToString());
    }

    public async Task<MembershipStatusDto> GetMembershipStatusAsync(
        Guid userId, Guid companyId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        var membership = user?.Memberships.FirstOrDefault(m => m.CompanyId == companyId);

        return membership is null
            ? new MembershipStatusDto(Guid.Empty, "NotFound")
            : new MembershipStatusDto(membership.Id.Value, membership.Status.ToString());
    }

    public async Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        if (user is null)
        {
            return [];
        }

        return user.Memberships
            .Select(m => new MembershipDto(m.Id.Value, m.CompanyId, m.Status.ToString()))
            .ToList();
    }

    public Task<bool> EmailExistsAsync(byte[] emailHash, CancellationToken ct = default)
        => users.ExistsByEmailHashAsync(emailHash, ct);

    public Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default)
        => users.CountUsersAsync(ct);

    public Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default)
        => users.CountActiveMembersAsync(companyId, ct);
}
