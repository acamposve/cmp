using System.Text.Json;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Puerto transversal de escritura de auditoría (Doc 11 §6.1, Doc 01 §4.4):
/// cualquier módulo audita sin acoplarse a Cmp.Modules.Audit.Infrastructure.
/// La implementación vive en el módulo Audit; el host la registra en DI.
/// </summary>
public interface IAuditRecorder
{
    /// <summary>Registra una entrada de auditoría con encadenamiento criptográfico
    /// (append-only). Lanza excepción si el payload contiene PII o datos
    /// restringidos (Doc 11 §3.1: fail-closed, la entrada no se persiste).</summary>
    Task RecordAsync(AuditEntryDraft draft, CancellationToken ct = default);
}

/// <summary>Categorías de auditoría del puerto transversal (Doc 11 §2.1).</summary>
public enum AuditEventCategory
{
    Identity,
    Users,
    Authorization,
    Commercial,
    Billing,
    Licenses,
    Security,
    System,
}

/// <summary>Tipo de actor del puerto transversal (Doc 11 §2.1).</summary>
public enum AuditEventActorType
{
    User,
    Process,
    System,
}

/// <summary>Origen técnico de la operación (Doc 11 §2.1).</summary>
public sealed record AuditEventOrigin(string? IpAddress, string? UserAgent, string Host);

/// <summary>Borrador de entrada de auditoría del puerto transversal (Doc 11 §6.1).
/// El payload Before/After será sanitizado antes de calcular el hash (Doc 11 §3.1).</summary>
public sealed record AuditEntryDraft(
    AuditEventCategory Category,
    AuditEventActorType ActorType,
    Guid ActorId,
    Guid? CompanyId,
    string Operation,
    string Entity,
    Guid EntityId,
    JsonDocument? BeforeState,
    JsonDocument? AfterState,
    AuditEventOrigin Origin,
    Guid? CorrelationId);
