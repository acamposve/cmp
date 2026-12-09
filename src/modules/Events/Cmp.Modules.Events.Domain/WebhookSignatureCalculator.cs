using System.Security.Cryptography;
using System.Text;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Firmador y verificador HMAC-SHA256 de webhooks (Doc 10 §5.1, constitution §11.6).
/// Cadena firmada: <c>timestamp.eventId.schemaVersion.rawBody</c>; la firma viaja en
/// <c>X-CMP-Signature: sha256=&lt;hex&gt;</c> y el timestamp en <c>X-CMP-Timestamp</c>.
/// Comparación en tiempo constante (regla 1) y anti-replay ±5 min (regla 2).
/// </summary>
public static class WebhookSignatureCalculator
{
    /// <summary>Ventana anti-replay (Doc 10 §5.1 regla 2).</summary>
    public static readonly TimeSpan ReplayWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Calcula la firma HMAC-SHA256 (hex lowercase) sobre
    /// <c>timestamp.eventId.schemaVersion.rawBody</c> con el secreto del endpoint.
    /// </summary>
    public static string ComputeSignature(
        long unixTimestamp, Guid eventId, string schemaVersion, string rawBody, byte[] secret)
    {
        var signedPayload = BuildSignedPayload(unixTimestamp, eventId, schemaVersion, rawBody);
        return Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(signedPayload)))
            .ToLowerInvariant();
    }

    /// <summary>
    /// Construye el valor de la cabecera X-CMP-Signature: <c>sha256=&lt;hex&gt;</c> (Doc 10 §5.1).
    /// </summary>
    public static string BuildSignatureHeader(
        long unixTimestamp, Guid eventId, string schemaVersion, string rawBody, byte[] secret) =>
        "sha256=" + ComputeSignature(unixTimestamp, eventId, schemaVersion, rawBody, secret);

    /// <summary>
    /// Verifica la firma con comparación en tiempo constante (Doc 10 §5.1 regla 1).
    /// </summary>
    public static bool Verify(
        long unixTimestamp, Guid eventId, string schemaVersion, string rawBody,
        byte[] secret, string signatureHeader)
    {
        if (signatureHeader.StartsWith("sha256=", StringComparison.Ordinal))
        {
            signatureHeader = signatureHeader["sha256=".Length..];
        }

        var expected = ComputeSignature(unixTimestamp, eventId, schemaVersion, rawBody, secret);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(signatureHeader);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    /// <summary>
    /// Valida la ventana anti-replay ±5 min (Doc 10 §5.1 regla 2): un webhook con
    /// timestamp fuera de la ventana se rechaza sin procesar.
    /// </summary>
    public static bool IsWithinReplayWindow(long unixTimestamp, DateTimeOffset receivedAtUtc) =>
        Math.Abs((receivedAtUtc - DateTimeOffset.FromUnixTimeSeconds(unixTimestamp)).TotalMinutes) <= 5;

    /// <summary>Construye la cadena firmada exacta (Doc 10 §5.1).</summary>
    private static string BuildSignedPayload(
        long unixTimestamp, Guid eventId, string schemaVersion, string rawBody) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{unixTimestamp}.{eventId}.{schemaVersion}.{rawBody}");
}
