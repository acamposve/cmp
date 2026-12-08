namespace Cmp.Modules.Authorization.Domain;

/// <summary>Identificador de rol (UUID v7, constitution §9.1).</summary>
public readonly record struct RoleId(Guid Value)
{
    public static RoleId New() => new(Guid.CreateVersion7());
}

/// <summary>Identificador de permiso de rol.</summary>
public readonly record struct RolePermissionId(Guid Value)
{
    public static RolePermissionId New() => new(Guid.CreateVersion7());
}

/// <summary>Identificador de asignación de rol de producto a membresía.</summary>
public readonly record struct MembershipProductRoleId(Guid Value)
{
    public static MembershipProductRoleId New() => new(Guid.CreateVersion7());
}

/// <summary>Identificador de override de permiso individual.</summary>
public readonly record struct MembershipPermissionOverrideId(Guid Value)
{
    public static MembershipPermissionOverrideId New() => new(Guid.CreateVersion7());
}

/// <summary>Identificador de producto (referencia lógica a cmp_products).</summary>
public readonly record struct ProductId(Guid Value);
