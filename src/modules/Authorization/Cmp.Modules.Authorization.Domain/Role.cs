using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Permiso incluido en un rol (Doc 02 §3.9bis: role_permissions).
/// </summary>
public sealed class RolePermissionGrant : Entity<RolePermissionId>
{
    public RoleId RoleId { get; private set; }

    public PermissionKey Permission { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private RolePermissionGrant()
        : base(default)
    {
        Permission = null!;
    }

    internal RolePermissionGrant(RoleId roleId, PermissionKey permission, DateTimeOffset createdAt)
        : base(RolePermissionId.New())
    {
        RoleId = roleId;
        Permission = permission;
        CreatedAt = createdAt;
    }
}

/// <summary>
/// Agregado raíz Role (Doc 05 §2.1). CompanyId null = rol estándar de plataforma
/// (compartido, de solo lectura para las empresas); NOT NULL = rol personalizado
/// de una empresa (ITenantEntity). Los estándar no son editables ni eliminables
/// por las empresas (Doc 05 §3.2).
/// </summary>
public sealed class Role : AggregateRoot<RoleId>, ITenantEntity
{
    private readonly List<RolePermissionGrant> _permissions = [];

    /// <summary>Empresa propietaria. NULL para roles estándar de plataforma.</summary>
    public Guid? CompanyId { get; private set; }

    /// <summary>Implementación de ITenantEntity (solo roles personalizados).</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId ?? Guid.Empty;
        set => CompanyId = value;
    }

    public RoleName Name { get; private set; } = null!;

    /// <summary>is_standard = (company_id IS NULL) — Doc 02 §3.9bis.</summary>
    public bool IsStandard => CompanyId is null;

    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyCollection<RolePermissionGrant> Permissions => _permissions.AsReadOnly();

    /// <summary>Rehidratación de permisos desde persistencia (uso interno de Infrastructure).</summary>
    public void AttachPermissions(IEnumerable<RolePermissionGrant> permissions)
    {
        _permissions.Clear();
        _permissions.AddRange(permissions);
    }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private Role()
        : base(default)
    {
        Name = null!;
    }

    private Role(RoleId id) : base(id)
    {
    }

    /// <summary>Crea un rol estándar de plataforma (company_id NULL, solo lectura para empresas).</summary>
    public static Role CreateStandard(RoleName name, IEnumerable<PermissionKey> permissions, DateTimeOffset createdAtUtc)
    {
        var role = new Role(RoleId.New()) { Name = name, CreatedAt = createdAtUtc };
        foreach (var permission in permissions)
        {
            role._permissions.Add(new RolePermissionGrant(role.Id, permission, createdAtUtc));
        }

        return role;
    }

    /// <summary>Crea un rol personalizado de empresa (company_id NOT NULL, Doc 05 §3.2).</summary>
    public static Role CreateCustom(Guid companyId, RoleName name, DateTimeOffset createdAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("Un rol personalizado requiere empresa propietaria.", nameof(companyId));
        }

        return new Role(RoleId.New()) { CompanyId = companyId, Name = name, CreatedAt = createdAtUtc };
    }

    /// <summary>Agrega un permiso a un rol personalizado. Los estándar son inmutables (Doc 05 §3.2).</summary>
    public Result AddPermission(PermissionKey permission, DateTimeOffset nowUtc)
    {
        if (IsStandard)
        {
            return Result.Failure(Error.Forbidden("role_standard_immutable", "Los roles estándar de plataforma no son editables."));
        }

        if (_permissions.Any(p => p.Permission.Equals(permission)))
        {
            return Result.Failure(Error.Conflict("role_permission_duplicated", "El permiso ya pertenece al rol."));
        }

        _permissions.Add(new RolePermissionGrant(Id, permission, nowUtc));
        return Result.Success();
    }

    /// <summary>Elimina un permiso de un rol personalizado.</summary>
    public Result RemovePermission(PermissionKey permission)
    {
        if (IsStandard)
        {
            return Result.Failure(Error.Forbidden("role_standard_immutable", "Los roles estándar de plataforma no son editables."));
        }

        var existing = _permissions.FirstOrDefault(p => p.Permission.Equals(permission));
        if (existing is null)
        {
            return Result.Failure(Error.NotFound("role_permission_not_found", "El permiso no pertenece al rol."));
        }

        _permissions.Remove(existing);
        return Result.Success();
    }
}
