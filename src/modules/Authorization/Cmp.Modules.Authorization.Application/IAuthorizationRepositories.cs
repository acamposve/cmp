using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application;

/// <summary>Repositorio de roles (Doc 05 §2.1).</summary>
public interface IRoleRepository
{
    Task<Role?> GetByIdAsync(RoleId id, CancellationToken ct = default);

    /// <summary>Roles visibles para la empresa: estándar (company_id NULL) + personalizados propios.</summary>
    Task<IReadOnlyList<Role>> ListForCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task<Role?> FindByNameAsync(Guid? companyId, RoleName name, CancellationToken ct = default);

    Task AddAsync(Role role, CancellationToken ct = default);

    Task UpdateAsync(Role role, CancellationToken ct = default);

    /// <summary>Devuelve true si el rol tiene asignaciones activas (MembershipProductRole).</summary>
    Task<bool> HasAssignmentsAsync(RoleId id, CancellationToken ct = default);

    Task DeleteAsync(Role role, CancellationToken ct = default);
}

/// <summary>Repositorio de asignaciones de rol por producto (Doc 05 §7.4).</summary>
public interface IMembershipProductRoleRepository
{
    Task<MembershipProductRole?> GetByMembershipAndProductAsync(
        Guid membershipId, ProductId productId, CancellationToken ct = default);

    Task<IReadOnlyList<MembershipProductRole>> ListByMembershipAsync(Guid membershipId, CancellationToken ct = default);

    /// <summary>Asignaciones vigentes de un rol (para resolver destinatarios de
    /// notificaciones, Doc 15 §5.1). Solo lectura.</summary>
    Task<IReadOnlyList<MembershipProductRole>> ListByRoleAsync(RoleId roleId, CancellationToken ct = default);

    Task AddAsync(MembershipProductRole assignment, CancellationToken ct = default);

    Task RemoveAsync(MembershipProductRole assignment, CancellationToken ct = default);
}

/// <summary>Repositorio de overrides de permisos individuales (Doc 05 §7.5).</summary>
public interface IMembershipPermissionOverrideRepository
{
    Task<MembershipPermissionOverride?> GetByIdAsync(MembershipPermissionOverrideId id, CancellationToken ct = default);

    Task<IReadOnlyList<MembershipPermissionOverride>> ListVigentByMembershipAsync(
        Guid membershipId, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task AddAsync(MembershipPermissionOverride overrideEntity, CancellationToken ct = default);

    Task RemoveAsync(MembershipPermissionOverride overrideEntity, CancellationToken ct = default);
}
