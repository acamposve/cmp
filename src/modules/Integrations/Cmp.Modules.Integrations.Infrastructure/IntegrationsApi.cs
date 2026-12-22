using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Cmp.Modules.Integrations.PublicApi;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>Implementación del contrato público en memoria (Doc 09 §6.4).</summary>
public sealed class IntegrationsApi(
    IM2mCredentialRepository credentials,
    IProductCapabilityApprovalRepository approvals,
    IM2mSecretHasher hasher) : IIntegrationsApi
{
    public async Task<M2mCredentialSummaryDto?> GetByClientIdAsync(
        string clientId, CancellationToken ct = default)
    {
        var credential = await credentials.GetByClientIdAsync(clientId, ct);
        return credential is null ? null : ToSummary(credential);
    }

    public async Task<bool> ValidateSecretAsync(
        string clientId, string secret, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        var credential = await credentials.GetByClientIdAsync(clientId, ct);
        if (credential is null)
        {
            // Tiempo constante aproximado incluso con ClientId inexistente (anti-enumeración).
            _ = hasher.Hash(secret);
            return false;
        }

        return credential.MatchesSecret(hasher.Hash(secret), DateTimeOffset.UtcNow);
    }

    public async Task<bool> HasCapabilityAsync(
        string clientId, string capabilityKey, CancellationToken ct = default)
    {
        var credential = await credentials.GetByClientIdAsync(clientId, ct);
        return credential is not null && credential.HasCapability(capabilityKey);
    }

    public async Task<IReadOnlyList<string>> GetApprovedCapabilitiesAsync(
        Guid productId, CancellationToken ct = default) =>
        (await approvals.ListByProductAsync(productId, ct))
            .Where(a => a.IsActive(DateTimeOffset.UtcNow))
            .Select(a => a.CapabilityKey)
            .ToList();

    public async Task<(int ActiveCredentials, int ConnectedProducts)> CountIntegrationsAsync(
        CancellationToken ct = default)
    {
        // Contadores para el dashboard (Doc 15 §5.2): solo lectura.
        var all = await credentials.ListAsync(ct);
        var active = all.Where(c => c.Status == M2mCredentialStatus.Active).ToList();
        return (active.Count, active.Select(c => c.ProductId).Distinct().Count());
    }

    private static M2mCredentialSummaryDto ToSummary(M2mCredential credential) =>
        new(
            credential.Id.Value,
            credential.ProductId,
            credential.ClientId,
            credential.Status.ToString(),
            credential.ExpiresAt,
            credential.GraceRotationEndsAt,
            credential.ApprovedCapabilities);
}
