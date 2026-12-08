using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application;

/// <summary>Crea un rol personalizado de empresa (Doc 05 §3.2, §5.2 POST /roles).</summary>
public sealed record CreateCustomRoleCommand(
    Guid CompanyId,
    string Name,
    IReadOnlyList<string> Permissions) : ICommand<CreateCustomRoleResponse>;

public sealed record CreateCustomRoleResponse(Guid RoleId);

/// <summary>Actualiza nombre y permisos de un rol personalizado propio (PUT /roles/{id}).</summary>
public sealed record UpdateCustomRoleCommand(
    Guid CompanyId,
    Guid RoleId,
    string Name,
    IReadOnlyList<string> Permissions) : ICommand;

/// <summary>Elimina un rol personalizado propio sin asignaciones (DELETE /roles/{id}).</summary>
public sealed record DeleteCustomRoleCommand(Guid CompanyId, Guid RoleId) : ICommand;

/// <summary>Asigna el rol principal de un producto a una membresía (PUT /memberships/{id}/roles).</summary>
public sealed record AssignMembershipProductRoleCommand(
    Guid CompanyId,
    Guid MembershipId,
    Guid ProductId,
    Guid RoleId,
    Guid ActingUserId) : ICommand;

/// <summary>Agrega un override de permiso individual (POST /memberships/{id}/permissions/overrides).</summary>
public sealed record AddPermissionOverrideCommand(
    Guid CompanyId,
    Guid MembershipId,
    Guid UserId,
    string PermissionKey,
    string Effect,
    DateTimeOffset? ExpiresAt,
    Guid ActingUserId) : ICommand<AddPermissionOverrideResponse>;

public sealed record AddPermissionOverrideResponse(Guid OverrideId);

/// <summary>Revoca un override de permiso individual (DELETE /memberships/{id}/permissions/overrides/{overrideId}).</summary>
public sealed record RevokePermissionOverrideCommand(
    Guid CompanyId,
    Guid MembershipId,
    Guid OverrideId,
    Guid ActingUserId) : ICommand;

/// <summary>Lista roles visibles para la empresa (estándar + personalizados propios).</summary>
public sealed record ListRolesQuery(Guid CompanyId) : IQuery<IReadOnlyList<RoleSummary>>;

public sealed record RoleSummary(Guid Id, Guid? CompanyId, string Name, bool IsStandard, IReadOnlyList<string> Permissions);

/// <summary>Permisos efectivos de una membresía para un producto (Doc 05 §5.1).</summary>
public sealed record GetEffectivePermissionsQuery(Guid MembershipId, Guid ProductId) : IQuery<IReadOnlySet<PermissionKey>>;
