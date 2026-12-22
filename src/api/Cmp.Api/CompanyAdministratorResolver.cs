using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Notifications.Application;

namespace Cmp.Api;

/// <summary>
/// Adaptador del puerto ICompanyAdministratorResolver (Doc 15 §5.1): resuelve los
/// usuarios con membresía activa (Identity) y rol estándar "Company Administrator"
/// (Authorization). Solo lectura; sin PII.
/// </summary>
public sealed class CompanyAdministratorResolver(
    IGlobalUserRepository crossModuleUsers,
    IRoleRepository roles,
    IMembershipProductRoleRepository roleAssignments) : ICompanyAdministratorResolver
{
    public async Task<IReadOnlyList<Guid>> GetActiveAdministratorUserIdsAsync(
        Guid companyId, CancellationToken ct = default)
    {
        // Rol estándar "Company Administrator" (CompanyId NULL, Doc 05 §4.2).
        var role = await roles.FindByNameAsync(
            null, RoleName.Create(StandardRoles.CompanyAdministrator)!, ct);
        if (role is null)
        {
            return [];
        }

        var assignments = await roleAssignments.ListByRoleAsync(role.Id, ct);
        if (assignments.Count == 0)
        {
            return [];
        }

        var members = await crossModuleUsers.ListActiveMembersAsync(companyId, ct);
        var activeMembershipIds = members
            .Select(m => m.Id.Value)
            .ToHashSet();

        // El destinatario es el USUARIO (GlobalUser.Id), no la membresía (Doc 15 §5.1).
        var membershipIdToUserId = members.ToDictionary(m => m.Id.Value, m => m.UserId.Value);
        return assignments
            .Where(a => activeMembershipIds.Contains(a.MembershipId))
            .Select(a => membershipIdToUserId[a.MembershipId])
            .Distinct()
            .ToList();
    }
}
