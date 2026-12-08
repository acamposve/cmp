using System.Text.Json;

namespace Cmp.Modules.Audit.PublicApi;

/// <summary>
/// Categorías de auditoría expuestas en el contrato público (espejo de
/// Cmp.Modules.Audit.Domain.AuditCategory, Doc 11 §6.1).
/// </summary>
public enum AuditCategoryDto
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

/// <summary>Tipo de actor del contrato público (Doc 11 §6.1).</summary>
public enum AuditActorTypeDto
{
    User,
    Process,
    System,
}

/// <summary>Origen técnico de la operación (Doc 11 §6.1).</summary>
public sealed record AuditOriginDto(string? IpAddress, string? UserAgent, string Host);

/// <summary>
/// Borrador de entrada de auditoría (Doc 11 §6.1). El payload Before/After será
/// sanitizado por el módulo antes de calcular el hash y persistir (Doc 11 §3.1).
/// </summary>
public sealed record AuditEntryDraft(
    AuditCategoryDto Category,
    AuditActorTypeDto ActorType,
    Guid ActorId,
    Guid? CompanyId,
    string Operation,
    string Entity,
    Guid EntityId,
    JsonDocument? BeforeState,
    JsonDocument? AfterState,
    AuditOriginDto Origin,
    Guid? CorrelationId);

/// <summary>Filtros de consulta de auditoría (Doc 11 §6.1): paginada, solo lectura.</summary>
public sealed record AuditQueryFilter(
    Guid? CompanyId = null,
    AuditCategoryDto? Category = null,
    Guid? ActorId = null,
    string? Entity = null,
    Guid? EntityId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>Resultado paginado de consulta (Doc 11 §6.1).</summary>
public sealed record AuditQueryResult(
    IReadOnlyList<AuditEntryDto> Items,
    int Page,
    int PageSize,
    long TotalCount);

/// <summary>DTO de entrada de auditoría (Doc 09 §4: inmutable, sin PII).</summary>
public sealed record AuditEntryDto(
    Guid Id,
    long SequenceNumber,
    DateTimeOffset OccurredAt,
    AuditCategoryDto Category,
    AuditActorTypeDto ActorType,
    Guid ActorId,
    Guid? CompanyId,
    string Operation,
    string Entity,
    Guid EntityId,
    JsonDocument? BeforeState,
    JsonDocument? AfterState,
    string? IpAddress,
    string? UserAgent,
    string Host,
    Guid? CorrelationId,
    string PreviousHash,
    string EntryHash);

/// <summary>
/// Resultado de la verificación de la cadena criptográfica en una ventana
/// (Doc 11 §4.3): detección exacta del primer bloque inválido.
/// </summary>
public sealed record ChainVerificationResult(
    bool IsValid,
    long EntriesVerified,
    Guid? BrokenAtAuditId,
    string? FailureReason);

/// <summary>Política de retención por categoría (Doc 11 §6.2).</summary>
public sealed record RetentionPolicyDto(AuditCategoryDto Category, int RetentionYears);
