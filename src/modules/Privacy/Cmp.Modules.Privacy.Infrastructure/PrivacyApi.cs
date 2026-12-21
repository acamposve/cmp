using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Cmp.Modules.Privacy.PublicApi;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>
/// Implementación del contrato público IPrivacyApi (Doc 13 §5.1): solo lectura,
/// sin PII en los DTOs (referencias por UUID v7). Consumido por Identity
/// (HasRequiredConsentsAsync) y Audit (verificación de evidencias).
/// </summary>
public sealed class PrivacyApi(
    IConsentRepository consents,
    IDataSubjectRequestRepository requests,
    ICryptoShreddingOrchestrator shredding) : IPrivacyApi
{
    /// <summary>Finalidades requeridas para operar (constitution §16.2: términos y condiciones).</summary>
    internal const string RequiredTermsPurpose = "terms.v1";

    public async Task<bool> HasRequiredConsentsAsync(Guid userId, CancellationToken ct = default)
    {
        var active = await consents.GetActiveByUserAndPurposeAsync(userId, RequiredTermsPurpose, ct);
        return active is not null;
    }

    public async Task<IReadOnlyList<ConsentSummaryDto>> GetActiveConsentsAsync(Guid userId, CancellationToken ct = default)
    {
        var list = await consents.ListByUserAsync(userId, ct);
        return list.Where(c => c.Status == ConsentStatus.Active)
            .Select(ToSummary)
            .ToList();
    }

    public async Task<ConsentSummaryDto?> GetConsentAsync(Guid consentId, CancellationToken ct = default)
    {
        var consent = await consents.GetByIdAsync(ConsentId.From(consentId), ct);
        return consent is null ? null : ToSummary(consent);
    }

    public async Task<IReadOnlyList<DataSubjectRequestSummaryDto>> GetOpenRequestsAsync(
        Guid? companyId, CancellationToken ct = default)
    {
        var open = await requests.ListOpenAsync(ct);
        return open
            .Where(r => companyId is null || r.CompanyId == companyId)
            .Select(ToRequestSummary)
            .ToList();
    }

    public async Task<bool> IsShreddedAsync(Guid userId, CancellationToken ct = default) =>
        await shredding.IsShreddedAsync(userId, ct);

    private static ConsentSummaryDto ToSummary(ConsentRecord consent) => new(
        consent.Id.Value,
        consent.UserId,
        consent.Purpose,
        consent.LegalBasis.ToString(),
        consent.TextVersion,
        consent.GrantedAtUtc,
        consent.Status.ToString(),
        consent.RevokedAt,
        consent.EvidenceDocumentId);

    private static DataSubjectRequestSummaryDto ToRequestSummary(DataSubjectRequest request) => new(
        request.Id.Value,
        request.UserId,
        request.RequestType.ToString(),
        request.Status.ToString(),
        request.SubmittedAtUtc,
        request.DueAtUtc,
        request.ResolvedAtUtc);
}
