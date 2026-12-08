namespace Cmp.Modules.Authorization.Domain;

/// <summary>Efecto de un override de permiso individual (Doc 05 §2.1, constitution §7.5).</summary>
public enum PermissionEffect
{
    Allow = 1,
    Deny = 2
}
