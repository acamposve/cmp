using Cmp.Modules.Notifications.Application;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// U3 (Doc 15 §5.1 regla 4): sanitización fail-closed — un payload con PII o
/// secretos se RECHAZA (excepción), jamás se envía parcialmente limpio.
/// </summary>
public sealed class NotificationPayloadSanitizerTests
{
    [Theory]
    [InlineData("Tarjeta 4111 1111 1111 1111")]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc")]
    [InlineData("sk-live-abc123def456ghi789jkl012mno345")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIEow==\n-----END RSA PRIVATE KEY-----")]
    public void SanitizeWithSecretOrPiiThrows(string payload)
    {
        Should.Throw<NotificationPayloadSanitizer.SanitizationException>(
            () => NotificationPayloadSanitizer.Sanitize(payload, "body"));
    }

    [Fact]
    public void SanitizeWithCleanTextPasses()
    {
        var clean = NotificationPayloadSanitizer.Sanitize("Factura 2026-001 vence pronto", "subject");
        clean.ShouldBe("Factura 2026-001 vence pronto");
    }

    [Fact]
    public void SanitizeWithOversizedTextThrows()
    {
        var longText = new string('a', 2001);
        Should.Throw<NotificationPayloadSanitizer.SanitizationException>(
            () => NotificationPayloadSanitizer.Sanitize(longText, "body"));
    }
}
