using Cmp.Modules.Documents.Domain;

namespace Cmp.Modules.Documents.Application;

/// <summary>Puerto de persistencia de metadatos de documentos (Doc 12 §2.2).</summary>
public interface IDocumentMetadataRepository
{
    Task AddAsync(DocumentMetadata document, CancellationToken ct = default);
    Task<DocumentMetadata?> FindByIdAsync(DocumentId id, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// W4-T7b: listado de metadatos de la empresa en contexto (RLS). Alimenta la
    /// vista Documentos de la SPA (Doc 16 §4.3); antes no existía listado y la
    /// vista llamaba a una ruta inexistente.
    /// </summary>
    Task<IReadOnlyList<DocumentMetadata>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default);
}

/// <summary>Puerto de cuotas de almacenamiento (Doc 12 §4.4).</summary>
public interface ICompanyStorageQuotaRepository
{
    Task<CompanyStorageQuota?> FindByCompanyIdAsync(Guid companyId, CancellationToken ct = default);
    Task AddAsync(CompanyStorageQuota quota, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// Crea la fila de cuota con límite por defecto si no existe (upsert atómico
    /// INSERT ... ON CONFLICT DO NOTHING, Doc 12 §4.4): dos ingestas concurrentes
    /// de la misma empresa nunca duplican la fila ni pierden la carrera.
    /// </summary>
    Task EnsureQuotaRowAsync(Guid companyId, long defaultLimitBytes, CancellationToken ct = default);
}

/// <summary>
/// Abstracción de Object Storage compatible con S3 (constitution §13.1, Doc 12 §2.4).
/// MinIO en desarrollo/staging; S3/R2/Blob en producción. Ningún módulo conoce el
/// proveedor concreto: solo esta interfaz. El bucket es privado: sin URLs públicas.
/// </summary>
public interface IDocumentStorage
{
    /// <summary>Sube el stream a la StorageKey determinista. El proveedor aplica
    /// cifrado en reposo (SSE). Idempotente por clave (Doc 12 §2.4).</summary>
    Task UploadAsync(string storageKey, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Abre el stream de lectura del objeto (el proxy lo verifica contra
    /// el SHA-256 de los metadatos antes de entregar, Doc 12 §4.1).</summary>
    Task<Stream> OpenReadStreamAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Borra el objeto (solo eliminación física autorizada, Doc 12 §4.3).</summary>
    Task DeleteObjectAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Verifica la existencia del objeto (conciliación y health checks).</summary>
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}

/// <summary>Solicitud de subida validada por el pipeline (Doc 12 §3).</summary>
public sealed record UploadDocumentRequest(
    Guid CompanyId,
    string FileName,
    string DeclaredContentType,
    Stream Content,
    DocumentType Type,
    Guid UploadedByUserId);

/// <summary>Resultado de la ingesta (Doc 12 §5.2: 201 + DocumentId).</summary>
public sealed record UploadDocumentResult(
    Guid DocumentId,
    string StorageKey,
    string Sha256Hash,
    long SizeBytes);
