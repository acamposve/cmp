using Cmp.BuildingBlocks.Infrastructure;
using Shouldly;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Escenario 5 (Doc 01 §5.8): el redactor de telemetría bloquea claves sensibles —
/// los valores nunca aparecen en claro en logs (constitution §14, §17.1).
/// </summary>
public sealed class TelemetryRedactorTests
{
    [Theory]
    [InlineData("password")]
    [InlineData("Password")]
    [InlineData("client_secret")]
    [InlineData("api-key")]
    [InlineData("Authorization")]
    [InlineData("session_token")]
    [InlineData("privateKey")]
    [InlineData("cookie")]
    [InlineData("credentials")]
    public void SensitiveKeysAreDetected(string key)
    {
        TelemetryRedactor.IsSensitiveKey(key).ShouldBeTrue();
    }

    [Theory]
    [InlineData("companyId")]
    [InlineData("email")]
    [InlineData("userId")]
    [InlineData("correlationId")]
    [InlineData("requestPath")]
    public void NonSensitiveKeysAreNotDetected(string key)
    {
        TelemetryRedactor.IsSensitiveKey(key).ShouldBeFalse();
    }

    [Fact]
    public void RedactReplacesValueForSensitiveKey()
    {
        TelemetryRedactor.Redact("password", "SuperSecret123").ShouldBe("[REDACTED]");
    }

    [Fact]
    public void RedactKeepsValueForSafeKey()
    {
        TelemetryRedactor.Redact("companyId", "abc").ShouldBe("abc");
    }

    [Fact]
    public void RedactedValueNeverContainsOriginal()
    {
        const string secret = "SuperSecretValue123";
        var redacted = TelemetryRedactor.Redact("api_key", secret);

        redacted.ShouldNotContain(secret);
        redacted.ShouldBe(TelemetryRedactor.RedactedValue);
    }

    [Fact]
    public void TraceProcessorRedactsSensitiveTags()
    {
        using var activity = new System.Diagnostics.Activity("test");
        activity.SetTag("password", "hunter2");
        activity.SetTag("companyId", "abc-123");

        var processor = new TelemetryRedactionProcessor();
        processor.OnEnd(activity);

        activity.GetTagItem("password").ShouldBe("[REDACTED]");
        activity.GetTagItem("companyId").ShouldBe("abc-123");
    }
}
