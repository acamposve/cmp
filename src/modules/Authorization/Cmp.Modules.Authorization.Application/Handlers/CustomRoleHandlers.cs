using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application.Handlers;

/// <summary>
/// Crea un rol personalizado de empresa validando que sus permisos no excedan
/// el techo de capacidades contratadas (Doc 05 §3.2, invariante 3 de §2.2).
/// </summary>
public sealed class CreateCustomRoleCommandHandler(
    IRoleRepository roles,
    IContractedCapabilitiesProvider capabilities) : ICommandHandler<CreateCustomRoleCommand, CreateCustomRoleResponse>
{
    public async Task<Result<CreateCustomRoleResponse>> Handle(CreateCustomRoleCommand command, CancellationToken cancellationToken)
    {
        var name = RoleName.Create(command.Name);
        if (name is null)
        {
            return Result.Failure<CreateCustomRoleResponse>(Error.Validation("role_name_invalid", "El nombre del rol no es válido."));
        }

        // Unicidad de nombre dentro de la empresa (Doc 02 §3.9bis).
        if (await roles.FindByNameAsync(command.CompanyId, name, cancellationToken) is not null)
        {
            return Result.Failure<CreateCustomRoleResponse>(Error.Conflict("role_name_duplicated", "Ya existe un rol con ese nombre en la empresa."));
        }

        // Techo del plan: todo permiso debe estar contratado y activo (invariante 3).
        var contracted = await capabilities.GetContractedCapabilitiesAsync(command.CompanyId, CmpPlatformProductId.Value, cancellationToken);
        foreach (var raw in command.Permissions)
        {
            var permission = PermissionKey.Create(raw);
            if (permission is null)
            {
                return Result.Failure<CreateCustomRoleResponse>(Error.Validation("permission_key_invalid", $"La clave '{raw}' no cumple el formato canónico."));
            }

            if (!contracted.Contains(permission))
            {
                return Result.Failure<CreateCustomRoleResponse>(Error.Validation(
                    "permission_not_contracted", $"El permiso '{raw}' excede el techo de capacidades contratadas."));
            }
        }

        var role = Role.CreateCustom(command.CompanyId, name, DateTimeOffset.UtcNow);
        foreach (var raw in command.Permissions)
        {
            role.AddPermission(PermissionKey.Create(raw)!, DateTimeOffset.UtcNow);
        }

        await roles.AddAsync(role, cancellationToken);
        return Result.Success(new CreateCustomRoleResponse(role.Id.Value));
    }

    /// <summary>Producto reservado de plataforma: los roles personalizados se validan contra el techo global.</summary>
    private static ProductId CmpPlatformProductId { get; } = new(Guid.Empty);
}
