namespace Cmp.Modules.Documents.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Documents (Doc 12 §5.1, Doc 01 §4.2).
/// Consumido por BillingDocuments (Doc 08), Privacy (constitution §16.2) y
/// SecurityIncidents (constitution §19.3). Solo lectura y verificación de
/// integridad; la ingesta y la eliminación viajan por los endpoints REST (Doc 12 §5.2).
/// </summary>
public interface IDocumentsApi
{
    /// <summary>Metadatos de un documento (sin contenido binario). Respeta RLS:
    /// devuelve null si el documento no pertenece al contexto de empresa.</summary>
    Task<DocumentMetadataDto?> GetMetadataAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Verifica la integridad (SHA-256) del objeto en el bucket contra los
    /// metadatos (Doc 12 §4.1). Consumida por SecurityIncidents (constitution §19.3).</summary>
    Task<bool> VerifyIntegrityAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Consumo de cuota de una empresa (bytes usados / cuota), para dashboard
    /// y alertas (Doc 12 §4.4, constitution §19.5).</summary>
    Task<StorageQuotaUsageDto> GetQuotaUsageAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Eliminación lógica (archivo permanente, constitution §13.6).</summary>
    Task<bool> ArchiveAsync(Guid documentId, Guid actorId, CancellationToken ct = default);

    /// <summary>
    /// Eliminación física autorizada (Doc 12 §4.3): exige step-up MFA verificado y
    /// motivo; rechaza InvoiceOriginal (constitution §13.6). Borra el objeto del
    /// bucket y retiene los metadatos como lápida.
    /// </summary>
    Task<bool> PhysicalDeleteAsync(
        Guid documentId, Guid actorId, string reason, bool stepUpVerified, CancellationToken ct = default);
}

/// <summary>Metadatos expuestos (técnicos, sin PII, constitution §14).</summary>
public sealed record DocumentMetadataDto(
    Guid DocumentId,
    Guid CompanyId,
    string StorageKey,
    string FileName,
    string FileExtension,
    string MimeType,
    long SizeBytes,
    string Sha256Hash,
    string DocumentType,
    string Status,
    Guid UploadedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset? PhysicallyDeletedAt);

/// <summary>Consumo de cuota (Doc 12 §5.1).</summary>
public sealed record StorageQuotaUsageDto(long UsedBytes, long QuotaBytes, double UsageRatio);
