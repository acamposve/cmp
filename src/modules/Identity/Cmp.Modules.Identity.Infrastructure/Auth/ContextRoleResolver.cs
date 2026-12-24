using Cmp.Modules.Authorization.PublicApi;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.Identity.Infrastructure.Auth;

/// <summary>
/// W4-T7b: administrador de plataforma declarado por operaciones (Doc 05 §3.1).
/// El email se compara por su hash HMAC (email_hash), nunca en claro.
/// </summary>
public sealed class PlatformAdministratorEntry
{
    /// <summary>Email de login del administrador (se normaliza a minúsculas).</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Rol de plataforma: CMP Admin Full, CMP Admin Operational o Privacy Administrator.</summary>
    public string Role { get; set; } = string.Empty;
}

/// <summary>
/// W4-T7b: directorio de administradores de plataforma (sección de
/// configuración <c>Identity:PlatformAdministrators</c>). Vacío por defecto:
/// fail-closed, nadie obtiene un rol de plataforma por omisión. La gestión
/// en base de datos de cuentas CMP Admin (Doc 05 §6.7) queda registrada como
/// desviación pendiente en el tracker.
/// </summary>
public sealed class PlatformAdministratorsOptions
{
    public const string SectionName = "Identity:PlatformAdministrators";

    public List<PlatformAdministratorEntry> Entries { get; set; } = [];
}

/// <summary>
/// W4-T7b: resolución del claim <c>role</c> (Doc 04 §4.1, Doc 05 §3). Plataforma:
/// directorio de administradores (solo roles de plataforma válidos). Empresa:
/// rol asignado a la membresía en el módulo Authorization; sin asignación, el
/// rol neutro de mínimo privilegio.
/// </summary>
public sealed class ContextRoleResolver(
    IOptions<PlatformAdministratorsOptions> options,
    IPiiEncryptor encryptor,
    IAuthorizationApi authorizationApi) : IContextRoleResolver
{
    /// <summary>Roles de plataforma admitidos en el directorio (Doc 05 §3.1).</summary>
    private static readonly HashSet<string> PlatformRoles = new(StringComparer.Ordinal)
    {
        "CMP Admin Full",
        "CMP Admin Operational",
        "Privacy Administrator"
    };

    public string? ResolvePlatformRole(GlobalUser user)
    {
        if (user.EmailHash is not { Length: > 0 } userHash)
        {
            return null;
        }

        foreach (var entry in options.Value.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Email) || !PlatformRoles.Contains(entry.Role))
            {
                continue;
            }

            var entryHash = encryptor.ComputeEmailHash(entry.Email.Trim().ToLowerInvariant());
            if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(entryHash, userHash))
            {
                return entry.Role;
            }
        }

        return null;
    }

    public async Task<string> ResolveMembershipRoleAsync(Guid membershipId, Guid companyId, CancellationToken ct = default)
    {
        var roleName = await authorizationApi.GetMembershipRoleNameAsync(membershipId, companyId, ct);

        // Un rol de plataforma jamás se hereda de una asignación de empresa: el
        // claim role de un token de empresa no puede activar IsPlatformAdmin.
        return roleName is null || PlatformRoles.Contains(roleName) ? ContextRoles.LeastPrivilege : roleName;
    }
}
