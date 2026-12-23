namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Matriz de roles administrativos globales y roles estándar de empresa (Doc 05 §3).
/// Los permisos se expresan como claves canónicas; el techo del plan se aplica en
/// la evaluación (invariante 3), por lo que estas definiciones son el catálogo
/// semilla del módulo.
/// </summary>
public static class StandardRoles
{
    // ================================================================
    // 3.1. Roles administrativos internos de CMP (Secciones 6.7, 6.8, 16.3)
    // ================================================================

    /// <summary>Acceso completo. Único autorizado a crear otros CMP Admin, anular
    /// facturas pagadas, reactivar empresas Deactivated y gestionar break-glass.</summary>
    public const string CmpAdminFull = "CMP Admin Full";

    /// <summary>Gestión comercial: suscripciones, facturas pendientes, pagos,
    /// suspensiones por mora, módulos, licencias. NO puede crear CMP Admin, anular
    /// facturas pagadas, reactivar empresas desactivadas ni tocar seguridad.</summary>
    public const string CmpAdminOperational = "CMP Admin Operational";

    /// <summary>Privacidad exclusivamente: crypto-shredding, eliminación/anonimización,
    /// consentimientos. Sin bypass comercial ni acceso a módulos comerciales.</summary>
    public const string PrivacyAdministrator = "Privacy Administrator";

    /// <summary>
    /// W4-T7b: roles de plataforma (portal de plataforma en la SPA, Doc 05 §3.1).
    /// Pertenecer a este conjunto NO implica el bypass de plataforma: ver
    /// <see cref="ActivatesPlatformContext"/>.
    /// </summary>
    public static readonly IReadOnlySet<string> PlatformAdminRoles = new HashSet<string>
    {
        CmpAdminFull,
        CmpAdminOperational,
        PrivacyAdministrator
    };

    /// <summary>
    /// W4-T7b: único rol del claim `role` que activa IsPlatformAdmin (bypass RLS y
    /// operaciones exclusivas de CMP Admin, Doc 05 §3.1). Fail-closed para el resto.
    /// </summary>
    public static bool ActivatesPlatformContext(string? role) =>
        string.Equals(role, CmpAdminFull, StringComparison.Ordinal);

    // ================================================================
    // 3.2. Roles estándar de empresa
    // ================================================================

    /// <summary>Administración de la empresa bajo el producto reservado cmp-platform.</summary>
    public const string CompanyAdministrator = "Company Administrator";

    /// <summary>Operación de módulos contratados; sin facturación ni invitaciones.</summary>
    public const string Manager = "Manager";

    /// <summary>Operación diaria; sin permisos de administración.</summary>
    public const string Operator = "Operator";

    /// <summary>Solo lectura sobre los módulos contratados.</summary>
    public const string Viewer = "Viewer";

    /// <summary>
    /// Permisos exclusivos de CMP Admin Full (Sección 6.7): crear/revocar otros
    /// CMP Admin, anular facturas Paid y reactivar empresas Deactivated.
    /// </summary>
    public static IReadOnlySet<PermissionKey> CmpAdminFullExclusivePermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("cmp-platform.administrators.create")!,
        PermissionKey.Create("cmp-platform.administrators.revoke")!,
        PermissionKey.Create("cmp-platform.invoices.void-paid")!,
        PermissionKey.Create("cmp-platform.companies.reactivate-deactivated")!,
        PermissionKey.Create("cmp-platform.security.manage")!,
        PermissionKey.Create("cmp-platform.breakglass.manage")!
    };

    /// <summary>
    /// Permisos de CMP Admin Operational: gestión comercial explícita. Excluye
    /// deliberadamente todo lo de CmpAdminFullExclusivePermissions (Doc 05 §3.1).
    /// </summary>
    public static IReadOnlySet<PermissionKey> CmpAdminOperationalPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("cmp-platform.subscriptions.manage")!,
        PermissionKey.Create("cmp-platform.invoices.manage-pending")!,
        PermissionKey.Create("cmp-platform.payments.register")!,
        PermissionKey.Create("cmp-platform.suspensions.delinquency")!,
        PermissionKey.Create("cmp-platform.companies.reactivate-regularized")!,
        PermissionKey.Create("cmp-platform.modules.manage")!,
        PermissionKey.Create("cmp-platform.licenses.manage")!,
        PermissionKey.Create("cmp-platform.integrations.support")!
    };

    /// <summary>
    /// Permisos de Privacy Administrator: privacidad exclusivamente (Sección 16.3).
    /// Sin bypass comercial: ninguna clave de facturación ni de módulos comerciales.
    /// </summary>
    public static IReadOnlySet<PermissionKey> PrivacyAdministratorPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("cmp-platform.privacy.crypto-shredding")!,
        PermissionKey.Create("cmp-platform.privacy.erasure-requests")!,
        PermissionKey.Create("cmp-platform.privacy.consentments")!
    };

    /// <summary>
    /// Permisos de Company Administrator bajo cmp-platform (Doc 05 §3.2): gestión de
    /// usuarios, invitaciones, roles personalizados y perfil de empresa.
    /// </summary>
    public static IReadOnlySet<PermissionKey> CompanyAdministratorPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("cmp-platform.users.invite")!,
        PermissionKey.Create("cmp-platform.users.manage")!,
        PermissionKey.Create("cmp-platform.roles.manage-custom")!,
        PermissionKey.Create("cmp-platform.roles.assign")!,
        PermissionKey.Create("cmp-platform.company.profile")!,
        PermissionKey.Create("cmp-platform.invoices.view")!
    };

    /// <summary>Permisos de Manager por producto comercial (Doc 05 §3.2).</summary>
    public static IReadOnlySet<PermissionKey> ManagerPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("{product}.modules.operate")!,
        PermissionKey.Create("{product}.licenses.view")!,
        PermissionKey.Create("{product}.users.view")!
    };

    /// <summary>Permisos de Operator por producto comercial (Doc 05 §3.2).</summary>
    public static IReadOnlySet<PermissionKey> OperatorPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("{product}.modules.operate")!
    };

    /// <summary>Permisos de Viewer por producto comercial (Doc 05 §3.2).</summary>
    public static IReadOnlySet<PermissionKey> ViewerPermissions { get; } = new HashSet<PermissionKey>
    {
        PermissionKey.Create("{product}.modules.view")!
    };

    /// <summary>
    /// Devuelve la definición (nombre, company_id null, permisos) de cada rol
    /// administrativo global para el seeding del catálogo.
    /// </summary>
    public static IEnumerable<(string Name, IReadOnlySet<PermissionKey> Permissions)> GlobalAdministrativeRoles()
    {
        yield return (CmpAdminFull, CmpAdminFullExclusivePermissions);
        yield return (CmpAdminOperational, CmpAdminOperationalPermissions);
        yield return (PrivacyAdministrator, PrivacyAdministratorPermissions);
    }
}
