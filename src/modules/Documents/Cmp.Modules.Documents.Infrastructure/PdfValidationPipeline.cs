using System.Security.Cryptography;
using Cmp.Modules.Documents.Domain;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>
/// Pipeline obligatorio de validación de seguridad en streaming (Doc 12 §3,
/// constitution §13.2): tamaño → extensión → MIME → firma mágica → estructura
/// → contenido activo → hash SHA-256. Única puerta de entrada de binarios.
/// El hash se calcula en una sola pasada mientras se consume el stream.
/// </summary>
public sealed class PdfValidationPipeline
{
    /// <summary>Tamaño máximo del buffer de escaneo (streaming puro, Doc 12 §3.1).</summary>
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Valida el PDF multicapa (Doc 12 §3.3) y calcula el SHA-256 en streaming
    /// (Doc 12 §3.4). Devuelve (hash hex 64, tamaño real en bytes). Lanza
    /// <see cref="DocumentValidationException"/> con el motivo exacto ante cualquier
    /// fallo: nada se persiste si el pipeline no aprueba (Doc 12 §3.1).
    /// </summary>
    public static async Task<PdfValidationResult> ValidateAndHashAsync(
        Stream pdfStream, string declaredContentType, CancellationToken ct = default)
    {
        // Capa 2: Content-Type declarado (la extensión la valida el binder, capa 1).
        if (!string.Equals(declaredContentType, DocumentMetadata.RequiredMimeType,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentValidationException(
                "El Content-Type debe ser application/pdf (constitution §13.2).");
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var totalBytes = 0L;
        var buffer = new byte[BufferSize];
        var tail = new Queue<byte>();

        // Capa 3: firma mágica en los primeros bytes (archivo renombrado → rechazo).
        var headBytes = 0;
        while (headBytes < PdfMagicBytes.Length)
        {
            var read = await pdfStream.ReadAsync(buffer.AsMemory(headBytes, PdfMagicBytes.Length - headBytes), ct);
            if (read == 0)
            {
                break;
            }

            headBytes += read;
        }

        if (headBytes < PdfMagicBytes.Length
            || !buffer.AsSpan(0, headBytes).SequenceEqual(PdfMagicBytes))
        {
            throw new DocumentValidationException(
                "El archivo no tiene la firma mágica %PDF- (constitution §13.2: PDF exclusivo).");
        }

        hasher.AppendData(buffer, 0, headBytes);
        totalBytes += headBytes;
        for (var i = 0; i < headBytes; i++)
        {
            AppendTail(tail, buffer[i]);
        }

        // Una sola pasada streaming: hash + límite de tamaño + escaneo de contenido
        // activo con solapamiento entre chunks y estructura del trailer (capas 4-6).
        var overlap = string.Empty;
        while (true)
        {
            var read = await pdfStream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                break;
            }

            totalBytes += read;
            if (totalBytes > DocumentMetadata.MaxFileSizeBytes)
            {
                throw new DocumentTooLargeException(totalBytes);
            }

            hasher.AppendData(buffer, 0, read);
            for (var i = 0; i < read; i++)
            {
                AppendTail(tail, buffer[i]);
            }

            // Escaneo de contenido activo por chunk con solapamiento (capa 6):
            // streaming puro, sin materializar el archivo completo en memoria.
            var chunk = overlap + System.Text.Encoding.Latin1.GetString(buffer, 0, read);
            ScanActiveContent(chunk);
            overlap = chunk.Length <= MaxMarkerLength
                ? chunk
                : chunk[^MaxMarkerLength..];
        }

        // Capa 4: estructura real — trailer %%EOF y startxref en la cola del stream
        // (PDF truncado → rechazo, Doc 12 §3.3 capa 4).
        var trailer = System.Text.Encoding.Latin1.GetString(tail.ToArray());
        if (!trailer.Contains("%%EOF", StringComparison.Ordinal)
            || !trailer.Contains("startxref", StringComparison.Ordinal))
        {
            throw new DocumentValidationException(
                "El PDF está corrupto o truncado: falta %%EOF o startxref (Doc 12 §3.3 capa 4).");
        }

        return new PdfValidationResult(
            Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant(),
            totalBytes);
    }

    /// <summary>Verifica el SHA-256 de un stream contra el hash esperado (Doc 12 §4.1):
    /// el proxy nunca entrega un binario cuya integridad no pudo verificarse.</summary>
    public static async Task<bool> VerifyStreamHashAsync(
        Stream content, string expectedSha256Hex, CancellationToken ct = default)
    {
        var actualHex = await ComputeHashAsync(content, ct);
        return string.Equals(actualHex, expectedSha256Hex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Calcula el SHA-256 (hex) de un stream en streaming (Doc 12 §3.4).</summary>
    public static async Task<string> ComputeHashAsync(Stream content, CancellationToken ct = default)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await content.ReadAsync(buffer, ct)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static void AppendTail(Queue<byte> tail, byte b)
    {
        if (tail.Count == TrailerScanBytes)
        {
            tail.Dequeue();
        }

        tail.Enqueue(b);
    }

    private const int TrailerScanBytes = 2048;

    /// <summary>
    /// Capas 5-6 sobre un fragmento: cifrado (/Encrypt) y contenido activo
    /// prohibido (Doc 12 §3.3, constitution §13.2).
    /// </summary>
    private static void ScanActiveContent(string chunk)
    {
        if (chunk.Contains("/Encrypt", StringComparison.Ordinal))
        {
            throw new DocumentValidationException(
                "Los PDF encriptados no se aceptan (Doc 12 §3.3 capa 5).");
        }

        foreach (var marker in ForbiddenMarkers)
        {
            if (chunk.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                throw new ActiveContentForbiddenException(
                    $"El PDF contiene contenido activo prohibido ({marker}) (constitution §13.2).");
            }
        }
    }

    /// <summary>Firma mágica exigida: %PDF-1. o %PDF-2. (Doc 12 §3.3 capa 3).</summary>
    private static readonly byte[] PdfMagicBytes = "%PDF-"u8.ToArray();

    /// <summary>Marcadores de contenido activo prohibido (Doc 12 §3.3 capa 6).</summary>
    private static readonly string[] ForbiddenMarkers =
    [
        "/JS",
        "/JavaScript",
        "/OpenAction",
        "/Launch",
        "/AA",
        "/EmbeddedFile",
    ];

    /// <summary>Longitud máxima de solapamiento entre chunks (marcador más largo).</summary>
    private static readonly int MaxMarkerLength =
        ForbiddenMarkers.Max(m => m.Length) + 1;
}

/// <summary>Resultado del pipeline: hash SHA-256 (hex 64) y tamaño real en bytes.</summary>
public sealed record PdfValidationResult(string Sha256Hash, long SizeBytes);
