using Cmp.BuildingBlocks.EventContracts;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Puerto de Object Storage compatible con S3 (Doc 12 §2.4, constitution §13.1).
/// MinIO en desarrollo/staging; S3/R2/Blob en producción. Ningún módulo conoce el
/// proveedor concreto: solo esta interfaz. Sin binarios en PostgreSQL (constitution §13.1).
/// </summary>
public interface IDocumentStorage
{
    /// <summary>Sube el stream a la StorageKey determinista. El proveedor aplica cifrado en reposo (SSE).</summary>
    Task UploadAsync(string storageKey, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Abre el stream de lectura del objeto (el proxy autenticado lo consume y verifica SHA-256).</summary>
    Task<Stream> OpenReadStreamAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Borra el objeto (solo eliminación física autorizada, Doc 12 §5.2).</summary>
    Task DeleteObjectAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Verifica la existencia del objeto (conciliación y health checks).</summary>
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}

/// <summary>
/// Puerto de escritura del Transactional Outbox (Doc 10 §4.1). El módulo emisor
/// encola el envelope dentro de SU transacción de negocio; el Worker lo publica
/// después con reintentos y Dead Letter.
/// </summary>
public interface IOutboxWriter
{
    /// <summary>
    /// Encola el envelope en cmp_events.outbox_messages dentro de la transacción de
    /// negocio en curso (status Pending, priority del envelope). Se persiste en el
    /// mismo commit que los cambios de negocio (Doc 10 §4.1).
    /// </summary>
    Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}
