namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Resolvedor determinista de permisos efectivos (Doc 05 §2.2, constitution §7.5):
/// <code>
/// Efectivos = ((Rol ∪ OverridesAllowVigentes) \ OverridesDenyVigentes) ∩ CapacidadesContratadasActivas
/// </code>
/// Invariantes garantizados:
/// 1. Deny-overrides: la resta se ejecuta después de la unión; ningún Allow (de rol
///    ni de otro override) anula un Deny vigente.
/// 2. Expiración automática: los overrides con expires_at &lt;= now quedan inactivos en
///    tiempo de evaluación (IsVigent), sin requerir jobs de limpieza.
/// 3. Techo del plan: la intersección final con las capacidades contratadas y activas
///    impide que roles u overrides otorguen capacidades no contratadas.
/// </summary>
public static class EffectivePermissionResolver
{
    /// <summary>Resuelve los permisos efectivos según la fórmula del Doc 05 §2.2.</summary>
    public static IReadOnlySet<PermissionKey> Resolve(
        IReadOnlySet<PermissionKey> rolePermissions,
        IEnumerable<MembershipPermissionOverride> overrides,
        IReadOnlySet<PermissionKey> contractedActiveCapabilities,
        DateTimeOffset now)
    {
        var vigents = overrides.Where(o => o.IsVigent(now)).ToList();

        var allow = rolePermissions
            .Union(vigents.Where(o => o.Effect == PermissionEffect.Allow)
                           .Select(o => o.Permission));

        var denied = vigents.Where(o => o.Effect == PermissionEffect.Deny)
                            .Select(o => o.Permission)
                            .ToHashSet();

        // Deny-overrides (resta tras la unión) + techo del plan (intersección final).
        return allow.Except(denied)
                    .Intersect(contractedActiveCapabilities)
                    .ToHashSet();
    }

    /// <summary>
    /// Evalúa un permiso puntual con motivo de denegación explícito (Doc 05 §5.1).
    /// </summary>
    public static (bool IsAllowed, string? DenialReason) Evaluate(
        PermissionKey permission,
        IReadOnlySet<PermissionKey> rolePermissions,
        IEnumerable<MembershipPermissionOverride> overrides,
        IReadOnlySet<PermissionKey> contractedActiveCapabilities,
        DateTimeOffset now)
    {
        var vigents = overrides.Where(o => o.IsVigent(now)).ToList();

        var denied = vigents.Any(o => o.Effect == PermissionEffect.Deny && o.Permission.Equals(permission));
        if (denied)
        {
            // Invariante 1: Deny-overrides — ningún Allow lo recupera.
            return (false, "denied_by_override");
        }

        var allowedByOverride = vigents.Any(o => o.Effect == PermissionEffect.Allow && o.Permission.Equals(permission));
        var allowedByRole = rolePermissions.Contains(permission);

        if (!allowedByRole && !allowedByOverride)
        {
            return (false, "not_granted");
        }

        // Invariante 3: techo del plan.
        if (!contractedActiveCapabilities.Contains(permission))
        {
            return (false, "capability_not_contracted");
        }

        return (true, null);
    }
}
