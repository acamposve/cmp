using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application.Handlers;

/// <summary>Actualiza un rol personalizado propio (Doc 05 §5.2 PUT /roles/{id}).</summary>
public sealed class UpdateCustomRoleCommandHandler(
    IRoleRepository roles,
    IContractedCapabilitiesProvider capabilities) : ICommandHandler<UpdateCustomRoleCommand>
{
    public async Task<Result> Handle(UpdateCustomRoleCommand command, CancellationToken cancellationToken)
    {
        var role = await roles.GetByIdAsync(new RoleId(command.RoleId), cancellationToken);
        if (role is null)
        {
            // Anti-enumeración: un rol de otra empresa responde 404 (Doc 05 §5.2).
            return Result.Failure(Error.NotFound("role_not_found", "Rol no encontrado."));
        }

        if (role.IsStandard)
        {
            return Result.Failure(Error.Forbidden("role_standard_immutable", "Los roles estándar de plataforma no son editables."));
        }

        if (role.CompanyId != command.CompanyId)
        {
            return Result.Failure(Error.NotFound("role_not_found", "Rol no encontrado."));
        }

        var name = RoleName.Create(command.Name);
        if (name is null)
        {
            return Result.Failure(Error.Validation("role_name_invalid", "El nombre del rol no es válido."));
        }

        var contracted = await capabilities.GetContractedCapabilitiesAsync(command.CompanyId, Guid.Empty, cancellationToken);
        var newPermissions = new List<PermissionKey>();
        foreach (var raw in command.Permissions)
        {
            var permission = PermissionKey.Create(raw);
            if (permission is null)
            {
                return Result.Failure(Error.Validation("permission_key_invalid", $"La clave '{raw}' no cumple el formato canónico."));
            }

            if (!contracted.Contains(permission))
            {
                return Result.Failure(Error.Validation(
                    "permission_not_contracted", $"El permiso '{raw}' excede el techo de capacidades contratadas."));
            }

            newPermissions.Add(permission);
        }

        // Reemplazo completo de permisos (semántica PUT).
        foreach (var existing in role.Permissions.ToList())
        {
            role.RemovePermission(existing.Permission);
        }

        foreach (var permission in newPermissions)
        {
            role.AddPermission(permission, DateTimeOffset.UtcNow);
        }

        await roles.UpdateAsync(role, cancellationToken);
        return Result.Success();
    }
}

/// <summary>Elimina un rol personalizado propio sin asignaciones (Doc 05 §5.2 DELETE /roles/{id}).</summary>
public sealed class DeleteCustomRoleCommandHandler(IRoleRepository roles) : ICommandHandler<DeleteCustomRoleCommand>
{
    public async Task<Result> Handle(DeleteCustomRoleCommand command, CancellationToken cancellationToken)
    {
        var role = await roles.GetByIdAsync(new RoleId(command.RoleId), cancellationToken);
        if (role is null || role.CompanyId != command.CompanyId)
        {
            return Result.Failure(Error.NotFound("role_not_found", "Rol no encontrado."));
        }

        if (role.IsStandard)
        {
            return Result.Failure(Error.Forbidden("role_standard_immutable", "Los roles estándar de plataforma no son eliminables."));
        }

        if (await roles.HasAssignmentsAsync(role.Id, cancellationToken))
        {
            return Result.Failure(Error.Conflict("role_in_use", "El rol tiene asignaciones activas."));
        }

        await roles.DeleteAsync(role, cancellationToken);
        return Result.Success();
    }
}
