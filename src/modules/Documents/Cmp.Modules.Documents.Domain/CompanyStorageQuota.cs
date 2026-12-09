using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Documents.Domain;

/// <summary>
/// Cuota de almacenamiento por empresa (Doc 12 §4.4, constitution §19.5): consumo
/// agregado de documentos Active + LogicallyArchived (excluyendo PhysicallyDeleted).
/// Las alertas de umbral (80 % / 95 %) no borran nada; al alcanzar el límite la
/// ingesta de NUEVOS documentos se bloquea, pero los InvoiceOriginal existentes
/// permanecen intactos y accesibles (constitution §13.6).
/// </summary>
public sealed class CompanyStorageQuota : AggregateRoot<Guid>, ITenantEntity
{
    /// <summary>Umbral de alerta por defecto: 80 % (Doc 12 §4.4).</summary>
    public const double DefaultAlertThresholdPct = 80.0;

    /// <summary>Umbral crítico de alerta (Doc 12 §4.4): 95 %.</summary>
    public const double CriticalAlertThresholdPct = 95.0;

    /// <summary>Cuota por defecto: 1 GB.</summary>
    public const long DefaultQuotaLimitBytes = 1_073_741_824;

    private CompanyStorageQuota() : base(default!) { } // EF

    private CompanyStorageQuota(Guid id) : base(id) { }

    /// <summary>Empresa propietaria: discriminador RLS (Doc 01 §5).</summary>
    public Guid CompanyId { get; set; }

    /// <summary>Límite de cuota en bytes (configurable por empresa, constitution §19.5).</summary>
    public long QuotaLimitBytes { get; private set; }

    /// <summary>Consumo agregado en bytes (Active + LogicallyArchived).</summary>
    public long UsedBytes { get; private set; }

    /// <summary>Último umbral de alerta emitido (None | Pct80 | Pct95, Doc 12 §4.4).</summary>
    public QuotaAlertThreshold LastAlertThreshold { get; private set; } = QuotaAlertThreshold.None;

    /// <inheritdoc />
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    /// <summary>Crea (o restablece) la cuota de una empresa con su límite configurado.</summary>
    public static CompanyStorageQuota Create(Guid companyId, long quotaLimitBytes, DateTimeOffset nowUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("El companyId es obligatorio.", nameof(companyId));
        }

        if (quotaLimitBytes <= 0)
        {
            throw new ArgumentException("El límite de cuota debe ser positivo.", nameof(quotaLimitBytes));
        }

        return new CompanyStorageQuota(companyId)
        {
            CompanyId = companyId,
            QuotaLimitBytes = quotaLimitBytes,
            UsedBytes = 0,
            LastAlertThreshold = QuotaAlertThreshold.None,
        };
    }

    /// <summary>Rehidrata la cuota desde la persistencia (Doc 01 §4.1: el repositorio
    /// reconstruye el agregado; sin fábrica pública de mutación).</summary>
    public static CompanyStorageQuota Rehydrate(
        Guid companyId, long quotaLimitBytes, long usedBytes, QuotaAlertThreshold lastAlertThreshold) =>
        new(companyId)
        {
            CompanyId = companyId,
            QuotaLimitBytes = quotaLimitBytes,
            UsedBytes = usedBytes,
            LastAlertThreshold = lastAlertThreshold,
        };

    /// <summary>
    /// Registra el consumo de un documento nuevo (ingesta). Lanza
    /// <see cref="StorageQuotaExceededException"/> si excede la cuota: la ingesta se
    /// bloquea pero NUNCA se borra nada (constitution §13.6).
    /// </summary>
    public void ReserveBytes(long sizeBytes)
    {
        if (sizeBytes <= 0)
        {
            throw new ArgumentException("El tamaño debe ser positivo.", nameof(sizeBytes));
        }

        if (UsedBytes + sizeBytes > QuotaLimitBytes)
        {
            throw new StorageQuotaExceededException(
                FormattableString.Invariant(
                    $"Cuota de almacenamiento excedida ({UsedBytes + sizeBytes} > {QuotaLimitBytes} bytes)."));
        }

        UsedBytes += sizeBytes;
    }

    /// <summary>Libera bytes tras una eliminación física autorizada.</summary>
    public void ReleaseBytes(long sizeBytes)
    {
        if (sizeBytes < 0)
        {
            throw new ArgumentException("El tamaño no puede ser negativo.", nameof(sizeBytes));
        }

        UsedBytes = Math.Max(0, UsedBytes - sizeBytes);
        RecomputeAlertThreshold();
    }

    /// <summary>
    /// Umbral de alerta actual según el consumo (Doc 12 §4.4): 80 % y 95 %.
    /// Las alertas no borran nada (constitution §19.5).
    /// </summary>
    public QuotaAlertThreshold EvaluateThreshold()
    {
        if (QuotaLimitBytes <= 0)
        {
            return QuotaAlertThreshold.None;
        }

        var usagePct = (double)UsedBytes * 100.0 / QuotaLimitBytes;
        return usagePct >= CriticalAlertThresholdPct
            ? QuotaAlertThreshold.Pct95
            : usagePct >= DefaultAlertThresholdPct
                ? QuotaAlertThreshold.Pct80
                : QuotaAlertThreshold.None;
    }

    /// <summary>Recalcula el umbral de alerta tras un cambio de consumo.</summary>
    public void RecomputeAlertThreshold() => LastAlertThreshold = EvaluateThreshold();

    /// <summary>Ratio de uso (0..1+) para dashboard y alertas (Doc 12 §5.1).</summary>
    public double UsageRatio => QuotaLimitBytes <= 0 ? 0 : (double)UsedBytes / QuotaLimitBytes;
}

/// <summary>Umbral de alerta de capacidad (Doc 12 §4.4, constitution §19.5).</summary>
public enum QuotaAlertThreshold
{
    /// <summary>Sin alerta emitida.</summary>
    None,

    /// <summary>Consumo ≥ 80 % de la cuota.</summary>
    Pct80,

    /// <summary>Consumo ≥ 95 % de la cuota.</summary>
    Pct95
}

/// <summary>La ingesta excede la cuota de la empresa (Doc 12 §4.4): 403 storage_quota_exceeded.</summary>
public sealed class StorageQuotaExceededException(string message) : InvalidOperationException(message);
