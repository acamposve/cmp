using System.Text.Json;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Identificador de una entrada de auditoría (UUID v7 generado por la aplicación,
/// Doc 11 §2.1, constitution §24.1).
/// </summary>
public sealed record AuditId
{
    public Guid Value { get; }

    private AuditId(Guid value) => Value = value;

    public static AuditId New() => new(Guid.CreateVersion7());

    public static AuditId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// Registro de auditoría append-only con encadenamiento criptográfico (Doc 11 §2.1,
/// constitution §14). Inmutable por diseño: ninguna propiedad tiene setter público;
/// la única operación de escritura es la inserción inicial con hash calculado.
/// Sin PII directa: las personas se referencian SOLO por UUID v7 (Doc 11 §3.2).
/// </summary>
public sealed class AuditEntry : Entity<AuditId>
{
    /// <summary>Secuencia monótona estricta sin huecos: 1, 2, 3… (Doc 11 §2.1 regla 2).
    /// Un hueco o duplicado es por sí mismo evidencia de manipulación.</summary>
    public long SequenceNumber { get; }

    /// <summary>Momento del evento en UTC (constitution §9: estricto UTC).</summary>
    public DateTimeOffset OccurredAt { get; }

    public AuditCategory Category { get; }

    public AuditActorType ActorType { get; }

    /// <summary>UserId UUID v7, identificador de proceso M2M o de sistema. NUNCA PII.</summary>
    public Guid ActorId { get; }

    /// <summary>Empresa afectada, cuando corresponda (null para eventos globales).</summary>
    public Guid? CompanyId { get; }

    /// <summary>Operación realizada, p. ej. "UserDeactivated" (Doc 11 §2.1).</summary>
    public string Operation { get; }

    /// <summary>Tipo de entidad afectada, p. ej. "CompanyMembership" (Doc 11 §2.1).</summary>
    public string Entity { get; }

    /// <summary>Identificador UUID v7 de la entidad afectada.</summary>
    public Guid EntityId { get; }

    /// <summary>Estado previo, JSONB sanitizado (Doc 11 §3.1). Null si no aplica.</summary>
    public JsonDocument? BeforeState { get; }

    /// <summary>Estado resultante, JSONB sanitizado (Doc 11 §3.1). Null si no aplica.</summary>
    public JsonDocument? AfterState { get; }

    /// <summary>Origen técnico de la operación (IP, User-Agent, host).</summary>
    public AuditOrigin Origin { get; }

    /// <summary>Correlación OTel (Doc 09 §6.3).</summary>
    public Guid? CorrelationId { get; }

    /// <summary>Hash del registro anterior (hex SHA-256, 64 chars). Génesis usa
    /// <see cref="AuditChain.GenesisHash"/> (Doc 11 §2.3).</summary>
    public string PreviousHash { get; }

    /// <summary>Hash propio del bloque completo (hex SHA-256, 64 chars), calculado
    /// sobre la serialización canónica encadenada al PreviousHash (Doc 11 §2.3).</summary>
    public string EntryHash { get; }

    private AuditEntry(
        AuditId id,
        long sequenceNumber,
        DateTimeOffset occurredAt,
        AuditCategory category,
        AuditActorType actorType,
        Guid actorId,
        Guid? companyId,
        string operation,
        string entity,
        Guid entityId,
        JsonDocument? beforeState,
        JsonDocument? afterState,
        AuditOrigin origin,
        Guid? correlationId,
        string previousHash,
        string entryHash)
        : base(id)
    {
        SequenceNumber = sequenceNumber;
        OccurredAt = occurredAt;
        Category = category;
        ActorType = actorType;
        ActorId = actorId;
        CompanyId = companyId;
        Operation = operation;
        Entity = entity;
        EntityId = entityId;
        BeforeState = beforeState;
        AfterState = afterState;
        Origin = origin;
        CorrelationId = correlationId;
        PreviousHash = previousHash;
        EntryHash = entryHash;
    }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private AuditEntry()
        : base(AuditId.From(default))
    {
        Operation = string.Empty;
        Entity = string.Empty;
        Origin = new AuditOrigin(null, null, string.Empty);
        PreviousHash = string.Empty;
        EntryHash = string.Empty;
    }

    /// <summary>
    /// Única forma de crear una entrada (Doc 11 §2.1): calcula EntryHash sobre la
    /// serialización canónica encadenada al PreviousHash. No existe constructor sin
    /// hash ni método de mutación. El payload DEBE llegar ya sanitizado: el recorder
    /// de aplicación aplica el AuditPayloadSanitizer antes de invocar este método.
    /// </summary>
    public static AuditEntry Create(
        long sequenceNumber,
        AuditCategory category,
        AuditActorType actorType,
        Guid actorId,
        Guid? companyId,
        string operation,
        string entity,
        Guid entityId,
        JsonDocument? beforeState,
        JsonDocument? afterState,
        AuditOrigin origin,
        Guid? correlationId,
        string previousHash,
        TimeProvider clock)
    {
        if (sequenceNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceNumber),
                "El número de secuencia es monótono estricto comenzando en 1 (Doc 11 §2.1).");
        }

        if (string.IsNullOrWhiteSpace(operation))
        {
            throw new ArgumentException("La operación es obligatoria.", nameof(operation));
        }

        if (string.IsNullOrWhiteSpace(entity))
        {
            throw new ArgumentException("La entidad es obligatoria.", nameof(entity));
        }

        if (string.IsNullOrWhiteSpace(previousHash) || previousHash.Length != 64)
        {
            throw new ArgumentException(
                "PreviousHash debe ser un hash SHA-256 hexadecimal de 64 caracteres (Doc 11 §2.3).",
                nameof(previousHash));
        }

        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("El actor es obligatorio (UUID v7).", nameof(actorId));
        }

        var id = AuditId.New();
        var occurredAt = clock.GetUtcNow();
        var entry = new AuditEntry(
            id, sequenceNumber, occurredAt, category, actorType, actorId, companyId,
            operation, entity, entityId, beforeState, afterState, origin, correlationId,
            previousHash, string.Empty);

        var entryHash = AuditChain.ComputeEntryHash(previousHash, entry);
        return new AuditEntry(
            id, sequenceNumber, occurredAt, category, actorType, actorId, companyId,
            operation, entity, entityId, beforeState, afterState, origin, correlationId,
            previousHash, entryHash);
    }

    /// <summary>
    /// Crea la entrada sin hash ni secuencia asignados (pendiente de encadenamiento).
    /// El repositorio de infraestructura le asigna sequence_number y previous_hash
    /// dentro del advisory lock (Doc 11 §2.4) y materializa el hash real.
    /// </summary>
    public static AuditEntry CreatePending(
        AuditCategory category,
        AuditActorType actorType,
        Guid actorId,
        Guid? companyId,
        string operation,
        string entity,
        Guid entityId,
        JsonDocument? beforeState,
        JsonDocument? afterState,
        AuditOrigin origin,
        Guid? correlationId)
    {
        if (string.IsNullOrWhiteSpace(operation))
        {
            throw new ArgumentException("La operación es obligatoria.", nameof(operation));
        }

        if (string.IsNullOrWhiteSpace(entity))
        {
            throw new ArgumentException("La entidad es obligatoria.", nameof(entity));
        }

        if (actorId == Guid.Empty)
        {
            throw new ArgumentException("El actor es obligatorio (UUID v7).", nameof(actorId));
        }

        return new AuditEntry(
            AuditId.New(), 0, default, category, actorType, actorId, companyId,
            operation, entity, entityId, beforeState, afterState, origin, correlationId,
            string.Empty, string.Empty);
    }

    /// <summary>Materializa el encadenamiento definitivo: asigna secuencia, previous
    /// hash y calcula el EntryHash canónico (solo invocable por el writer dentro del
    /// advisory lock, Doc 11 §2.4).</summary>
    public AuditEntry Chain(long sequenceNumber, string previousHash, TimeProvider clock)
    {
        if (sequenceNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceNumber),
                "El número de secuencia es monótono estricto comenzando en 1 (Doc 11 §2.1).");
        }

        if (string.IsNullOrWhiteSpace(previousHash) || previousHash.Length != 64)
        {
            throw new ArgumentException(
                "PreviousHash debe ser un hash SHA-256 hexadecimal de 64 caracteres (Doc 11 §2.3).",
                nameof(previousHash));
        }

        var occurredAt = OccurredAt == default ? clock.GetUtcNow() : OccurredAt;
        var chained = new AuditEntry(
            Id, sequenceNumber, occurredAt, Category, ActorType, ActorId, CompanyId,
            Operation, Entity, EntityId, BeforeState, AfterState, Origin, CorrelationId,
            previousHash, string.Empty);

        return new AuditEntry(
            chained.Id, chained.SequenceNumber, chained.OccurredAt, chained.Category,
            chained.ActorType, chained.ActorId, chained.CompanyId, chained.Operation,
            chained.Entity, chained.EntityId, chained.BeforeState, chained.AfterState,
            chained.Origin, chained.CorrelationId, previousHash,
            AuditChain.ComputeEntryHash(previousHash, chained));
    }

    /// <summary>Rehidrata una entrada persistida (solo infraestructura/verificación).</summary>
    public static AuditEntry Rehydrate(
        AuditId id, long sequenceNumber, DateTimeOffset occurredAt, AuditCategory category,
        AuditActorType actorType, Guid actorId, Guid? companyId, string operation, string entity,
        Guid entityId, JsonDocument? beforeState, JsonDocument? afterState, AuditOrigin origin,
        Guid? correlationId, string previousHash, string entryHash)
        => new(id, sequenceNumber, occurredAt, category, actorType, actorId, companyId,
            operation, entity, entityId, beforeState, afterState, origin, correlationId,
            previousHash, entryHash);
}
