using Cmp.BuildingBlocks.Application;
using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.SecurityIncidents.Tests;

/// <summary>
/// Pruebas de aplicación del módulo SecurityIncidents (Doc 14 §3.3-3.4, §4-5,
/// matriz U4-U9): notificación Critical, sanitizador fail-closed, deduplicación,
/// retención 90d y permanencia de incidentes.
/// </summary>
public class SecurityIncidentApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly ISecurityIncidentRepository _incidents = Substitute.For<ISecurityIncidentRepository>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();
    private readonly ISecurityNotificationPort _notifications = Substitute.For<ISecurityNotificationPort>();
    private readonly SecurityIncidentService _service;

    public SecurityIncidentApplicationTests()
    {
        _service = new SecurityIncidentService(_incidents, _audit, _notifications);
    }

    /// <summary>U4: un incidente Critical notifica SIEMPRE a CMP Admin (Doc 14 §4.2 regla 2).</summary>
    [Fact]
    public async Task OpenCriticalIncidentNotifiesCmpAdmin()
    {
        var incident = await _service.OpenAsync(new OpenIncidentCommand(
            "Rotura de cadena de auditoría", "Critical", "AuditChainVerification",
            null, "audit.chain_broken:seq-42", Guid.NewGuid(), Now));

        incident.Severity.ShouldBe(IncidentSeverity.Critical);
        await _notifications.Received(1).NotifyCriticalIncidentAsync(incident, Arg.Any<CancellationToken>());
    }

    /// <summary>U4 (negativo): severidades menores no notifican de inmediato.</summary>
    [Fact]
    public async Task OpenNonCriticalIncidentDoesNotNotify()
    {
        await _service.OpenAsync(new OpenIncidentCommand(
            "Anomalía contenida", "Low", "AutomatedDetection",
            null, null, Guid.NewGuid(), Now));

        await _notifications.DidNotReceive().NotifyCriticalIncidentAsync(Arg.Any<SecurityIncident>(), Arg.Any<CancellationToken>());
    }

    /// <summary>U5: el sanitizador rechaza PII (correo) — fail-closed, no limpia.</summary>
    [Theory]
    [InlineData("Intento de acceso de user@empresa.com")]
    [InlineData("token=abc123def456")]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiJ9.e30.sig")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("4111 1111 1111 1111")]
    public void SanitizerRejectsPiiAndSecrets(string text)
    {
        var ex = Assert.Throws<IncidentTextSanitizer.SanitizationException>(
            () => IncidentTextSanitizer.Sanitize(text, "El título"));
        ex.Message.ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>U5 (negativo): texto técnico sin PII pasa (UUIDs, IPs, hashes truncados).</summary>
    [Theory]
    [InlineData("Fuerza bruta desde 203.0.113.7 (hash 9f8c…), 12 intentos")]
    [InlineData("Sesión 0195a3e2-7b3c-7abc-9d2e-3f4a5b6c7d8e revocada")]
    public void SanitizerAcceptsTechnicalText(string text)
    {
        IncidentTextSanitizer.Sanitize(text, "El título").ShouldBe(text.Trim());
    }

    /// <summary>U6: la señal recurrente deduplica — actualiza el incidente abierto, no crea uno nuevo.</summary>
    [Fact]
    public async Task RepeatedSignalDeduplicatesIntoOpenIncident()
    {
        var existing = SecurityIncident.Open(
            "Fuerza bruta en autenticación", IncidentSeverity.High,
            IncidentSource.AutomatedDetection, null, Now.AddMinutes(-5), "auth.brute_force:ip-hash-1");
        _incidents.FindOpenByDedupeKeyAsync("auth.brute_force:ip-hash-1", Arg.Any<CancellationToken>())
            .Returns(existing);

        var result = await _service.OpenAsync(new OpenIncidentCommand(
            "Fuerza bruta en autenticación", "High", "AutomatedDetection",
            null, "auth.brute_force:ip-hash-1", Guid.NewGuid(), Now));

        result.Id.ShouldBe(existing.Id);
        await _incidents.DidNotReceive().AddAsync(Arg.Any<SecurityIncident>(), Arg.Any<CancellationToken>());
        await _incidents.Received(1).UpdateAsync(existing, Arg.Any<CancellationToken>());
        existing.Timeline.ShouldContain(e => e.Entry.Contains("deduplicada"));
    }

    /// <summary>U6 (negativo): sin incidente abierto con la misma clave, se crea uno nuevo.</summary>
    [Fact]
    public async Task SignalWithoutOpenIncidentCreatesNew()
    {
        _incidents.FindOpenByDedupeKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((SecurityIncident?)null);

        var result = await _service.OpenAsync(new OpenIncidentCommand(
            "Fuerza bruta en autenticación", "High", "AutomatedDetection",
            null, "auth.brute_force:ip-hash-2", Guid.NewGuid(), Now));

        await _incidents.Received(1).AddAsync(Arg.Any<SecurityIncident>(), Arg.Any<CancellationToken>());
        result.DedupeKey.ShouldBe("auth.brute_force:ip-hash-2");
    }

    /// <summary>U8: la purga de retención elimina solo señales vencidas (90d) y audita la purga.</summary>
    [Fact]
    public async Task RetentionPurgesExpiredSignalsOnly()
    {
        var clock = new FixedClock(Now);
        var signals = Substitute.For<IDetectionSignalRepository>();
        signals.PurgeOlderThanAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var cutoff = callInfo.Arg<DateTimeOffset>();
                // El corte debe ser exactamente now - 90 días (retención constitution §18.1).
                cutoff.ShouldBe(Now.AddDays(-90));
                return 7;
            });
        var audit = Substitute.For<IAuditRecorder>();
        var job = new SecurityLogRetentionJob(signals, audit, clock, Substitute.For<Microsoft.Extensions.Logging.ILogger<SecurityLogRetentionJob>>());

        var purged = await job.PurgeExpiredSignalsAsync();

        purged.ShouldBe(7);
        await audit.Received(1).RecordAsync(
            Arg.Is<AuditEntryDraft>(d => d.Operation == "security.signals.purged"), Arg.Any<CancellationToken>());
    }

    /// <summary>U9: la purga de retención JAMÁS toca los incidentes (permanentes, constitution §18.1).</summary>
    [Fact]
    public async Task RetentionNeverTouchesIncidents()
    {
        var clock = new FixedClock(Now);
        var signals = Substitute.For<IDetectionSignalRepository>();
        signals.PurgeOlderThanAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(3);
        var job = new SecurityLogRetentionJob(
            signals, Substitute.For<IAuditRecorder>(), clock,
            Substitute.For<Microsoft.Extensions.Logging.ILogger<SecurityLogRetentionJob>>());

        await job.PurgeExpiredSignalsAsync();

        // El trabajo solo invoca al repositorio de señales: no existe operación de
        // purga para incidentes en ISecurityIncidentRepository (invariante estructural).
        await _incidents.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
        typeof(ISecurityIncidentRepository)
            .GetMethods()
            .ShouldNotContain(m => m.Name.Contains("Purge", StringComparison.OrdinalIgnoreCase),
                "los incidentes son permanentes (constitution §18.1): el repositorio no expone purga");
    }

    /// <summary>U10 complementaria: el pipeline de anomalías abre incidente y aplica contención acotada.</summary>
    [Fact]
    public async Task AnomalyDetectionOpensIncidentWithBoundedContainment()
    {
        var clock = new FixedClock(Now);
        var signals = Substitute.For<IDetectionSignalRepository>();
        signals.ListOffendersAsync("auth.brute_force", 10, Arg.Any<DateTimeOffset>(), Now, Arg.Any<CancellationToken>())
            .Returns([new DetectionSignalOffender("ip-hash-3", null, null)]);
        var notifications = Substitute.For<ISecurityNotificationPort>();
        var containment = Substitute.For<IContainmentPort>();
        containment.ApplyAsync(Arg.Any<ContainmentAction>(), Arg.Any<CancellationToken>()).Returns(true);
        var detection = new AnomalyDetectionService(
            signals, _incidents, notifications, containment, clock,
            Substitute.For<Microsoft.Extensions.Logging.ILogger<AnomalyDetectionService>>());

        var opened = await detection.EvaluateAsync();

        opened.ShouldBe(1);
        await _incidents.Received(1).AddAsync(
            Arg.Is<SecurityIncident>(i => i.Severity == IncidentSeverity.High
                && i.DedupeKey == "auth.brute_force:ip-hash-3"),
            Arg.Any<CancellationToken>());
        await containment.Received(1).ApplyAsync(
            Arg.Is<ContainmentAction>(a => a.ActionType == ContainmentActionTypes.RateLimitIp
                && a.TargetKey == "ip-hash-3"),
            Arg.Any<CancellationToken>());
    }

    /// <summary>Invariante de contención (Doc 14 §3.4): el pipeline jamás suspende empresas —
    /// la lista cerrada de acciones no contiene ninguna acción de suspensión de Company.</summary>
    [Fact]
    public void ContainmentActionsNeverSuspendCompanies()
    {
        ContainmentActionTypes.Allowed.ShouldNotContain(a =>
            a.Contains("Suspend", StringComparison.OrdinalIgnoreCase) ||
            a.Contains("Company", StringComparison.OrdinalIgnoreCase) && a.Contains("Suspend", StringComparison.OrdinalIgnoreCase));
        ContainmentActionTypes.Allowed.ShouldBe([
            ContainmentActionTypes.RateLimitIp,
            ContainmentActionTypes.RevokeSession,
            ContainmentActionTypes.BlockEndpoint,
            ContainmentActionTypes.RevokeCredential,
            ContainmentActionTypes.BlockSession,
        ]);
    }

    /// <summary>El pipeline rechaza claves de actor con PII (constitution §14).</summary>
    [Fact]
    public async Task RecordSignalRejectsActorKeyWithPii()
    {
        var clock = new FixedClock(Now);
        var signals = Substitute.For<IDetectionSignalRepository>();
        var detection = new AnomalyDetectionService(
            signals, _incidents, Substitute.For<ISecurityNotificationPort>(), null, clock,
            Substitute.For<Microsoft.Extensions.Logging.ILogger<AnomalyDetectionService>>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => detection.RecordSignalAsync(
            new DetectionSignal("auth.brute_force", "user@empresa.com", null, null, Now, Guid.CreateVersion7())));
    }
}

/// <summary>Reloj fijo para pruebas (patrón ConsentServiceTests, Doc 14 §4.1 UTC estricto).</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
