namespace Cmp.Modules.Integrations.Application;

/// <summary>Snapshot de una licencia incluida en el digest (Doc 09 §5.3).</summary>
public sealed record SyncDigestLicense(
    Guid LicenseId,
    Guid ModuleId,
    long? CoverageEndAtEpoch);

/// <summary>Snapshot de una suscripción activa de la empresa para el producto.</summary>
public sealed record SyncDigestSubscription(
    Guid SubscriptionId,
    Guid ProductId,
    string Status,
    long CurrentPeriodEndEpoch,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds);

/// <summary>
/// Entrada canónica del digest de estado (Doc 09 §5.3). No contiene PII; solo
/// identificadores técnicos, estados y contadores.
/// </summary>
public sealed record SyncDigestSnapshot(
    string CompanyStatus,
    IReadOnlyList<SyncDigestLicense> ActiveLicenses,
    IReadOnlyList<SyncDigestSubscription> ActiveSubscriptions,
    long EffectivePermissionsEpoch,
    int UserQuotaLimit,
    int SchemaVersion);

/// <summary>Respuesta pública del Sync Digest (Doc 09 §5.2).</summary>
public sealed record SyncDigestResponse(
    Guid CompanyId,
    Guid ProductId,
    string Digest,
    long StateEpoch,
    DateTimeOffset ComputedAtUtc,
    int SchemaVersion);
