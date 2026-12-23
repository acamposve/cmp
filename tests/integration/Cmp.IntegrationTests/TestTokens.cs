using Cmp.Modules.Identity.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.IntegrationTests;

/// <summary>
/// W4-T7b: tokens de prueba firmados con el servicio ES256 real del host. El
/// onboarding (POST /companies, POST /invitations) ya no es anónimo: lo ejecuta
/// un CMP Admin con token de plataforma (constitution §4.2).
/// </summary>
internal static class TestTokens
{
    public static string PlatformAdmin(IServiceProvider services, string role = "CMP Admin Full")
        => services.GetRequiredService<IJwtTokenService>().IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, role, ["pwd", "Totp"], Guid.CreateVersion7(), DateTimeOffset.UtcNow, 10)).Token;

    /// <summary>Token contextual de empresa (company_id + membership_id) con rol de empresa.</summary>
    public static string Company(IServiceProvider services, Guid companyId, string role = "Company Administrator")
        => services.GetRequiredService<IJwtTokenService>().IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), companyId, Guid.CreateVersion7(), role, ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow, 10)).Token;
}
