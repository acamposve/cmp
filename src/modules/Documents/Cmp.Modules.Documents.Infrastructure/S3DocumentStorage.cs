using Amazon.S3;
using Amazon.S3.Model;
using Cmp.Modules.Documents.Application;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>Opciones del bucket de documentos (Doc 12 §2.4): privado, con SSE.</summary>
public sealed class DocumentStorageOptions
{
    /// <summary>Endpoint (MinIO local/staging; vacío = AWS S3 real).</summary>
    public string ServiceUrl { get; set; } = string.Empty;

    /// <summary>Access key (Secret Manager en producción, Doc 12 §2.4 regla 4).</summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>Secret key (Secret Manager en producción, Doc 12 §2.4 regla 4).</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>Bucket privado de documentos.</summary>
    public string BucketName { get; set; } = "cmp-documents";

    /// <summary>Fuerza path-style (MinIO exige path-style; S3 virtual-hosted).</summary>
    public bool ForcePathStyle { get; set; } = true;

    /// <summary>
    /// Cifrado en reposo SSE (Doc 12 §2.4 regla 3): SSE-S3 (AES-256) en producción;
    /// desactivado en MinIO local (sin KMS, nota de despliegue Doc 12 §2.4).
    /// </summary>
    public bool EnableServerSideEncryption { get; set; } = true;
}

/// <summary>
/// Object Storage compatible con S3 (constitution §13.1, Doc 12 §2.4): una sola
/// implementación sirve MinIO (dev/staging) y AWS S3/R2/Blob (producción) vía la
/// API S3. Bucket privado: sin URLs públicas ni pre-firmadas (Doc 12 §4.1 regla 2).
/// El cifrado en reposo (SSE) lo aplica el proveedor al escribir.
/// </summary>
public sealed class S3DocumentStorage(IAmazonS3 s3, DocumentStorageOptions options) : IDocumentStorage
{
    public async Task UploadAsync(
        string storageKey, Stream content, string contentType, CancellationToken ct = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = options.BucketName,
            Key = storageKey,
            InputStream = content,
            ContentType = contentType,
            // Cifrado en reposo (Doc 12 §2.4 regla 3): SSE-S3 (AES-256) en producción.
            ServerSideEncryptionMethod = options.EnableServerSideEncryption
                ? ServerSideEncryptionMethod.AES256
                : ServerSideEncryptionMethod.None,
        };
        await s3.PutObjectAsync(request, ct);
    }

    public async Task<Stream> OpenReadStreamAsync(string storageKey, CancellationToken ct = default)
    {
        var response = await s3.GetObjectAsync(new GetObjectRequest
        {
            BucketName = options.BucketName,
            Key = storageKey,
        }, ct);
        return response.ResponseStream;
    }

    public async Task DeleteObjectAsync(string storageKey, CancellationToken ct = default) =>
        await s3.DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = options.BucketName,
            Key = storageKey,
        }, ct);

    public async Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default)
    {
        try
        {
            var response = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = options.BucketName,
                Key = storageKey,
            }, ct);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }


}
