using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Tests;

/// <summary>W4-T7b: doble del resolutor del claim role (directorio de plataforma + Authorization).</summary>
public sealed class FakeContextRoleResolver(string? platformRole = null, string membershipRole = "Company Administrator")
    : IContextRoleResolver
{
    public string? ResolvePlatformRole(GlobalUser user) => platformRole;

    public Task<string> ResolveMembershipRoleAsync(Guid membershipId, Guid companyId, CancellationToken ct = default)
        => Task.FromResult(membershipRole);
}
