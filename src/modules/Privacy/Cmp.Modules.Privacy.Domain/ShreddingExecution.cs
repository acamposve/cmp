using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Privacy.Domain;

/// <summary>Identificador fuerte de ejecución de Crypto-Shredding (UUID v7).</summary>
public sealed record ShreddingExecutionId
{
    public Guid Value { get; }

    private ShreddingExecutionId(Guid value)
    {
        Value = value;
    }

    public static ShreddingExecutionId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de ejecución no puede ser vacío.", nameof(value));
        }

        return new ShreddingExecutionId(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Resultado de la verificación de irrecuperabilidad (Doc 13 §4.1 paso 5, §4.3).</summary>
public enum ShreddingVerification
{
    /// <summary>Identity confirmó: claves inexistentes y columnas purgadas.</summary>
    Verified,

    /// <summary>La verificación posterior no confirmó el shredding (fail-closed).</summary>
    Failed,
}

/// <summary>
/// Evidencia técnica append-only de una ejecución de Crypto-Shredding (Doc 13 §4.1
/// paso 5 y §4.3 regla 4): registra quién ejecutó, cuándo, contra qué solicitud y el
/// resultado de la verificación de irrecuperabilidad. Sin PII: solo UUIDs y contadores.
/// La fila jamás se modifica ni elimina (constitution §16.2); la re-verificación
/// periódica del Worker consulta estas filas.
/// </summary>
public sealed class ShreddingExecution : AggregateRoot<ShreddingExecutionId>
{
    /// <summary>Titular sometido a shredding (UUID v7, ya no resoluble a PII).</summary>
    public Guid UserId { get; private set; }

    /// <summary>Solicitud que originó la ejecución; null para ejecuciones administrativas.</summary>
    public Guid? RequestId { get; private set; }

    public DateTimeOffset ExecutedAtUtc { get; private set; }

    public Guid ExecutedByUserId { get; private set; }

    public ShreddingVerification Verification { get; private set; }

    /// <summary>Número de claves individuales destruidas en el Secret Manager (evidencia sin PII).</summary>
    public int KeysDestroyed { get; private set; }

    /// <summary>Notas técnicas de la ejecución (sin PII, Doc 11 §3.1).</summary>
    public string? EvidenceNotes { get; private set; }

    private ShreddingExecution(ShreddingExecutionId id) : base(id)
    {
    }

    /// <summary>Registra la ejecución verificada del shredding (Doc 13 §4.1 paso 5).</summary>
    public static ShreddingExecution Record(
        Guid userId,
        Guid? requestId,
        Guid executedByUserId,
        ShreddingVerification verification,
        int keysDestroyed,
        DateTimeOffset occurredAtUtc,
        string? evidenceNotes = null)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El titular del shredding es obligatorio.", nameof(userId));
        }

        if (verification == ShreddingVerification.Verified && keysDestroyed < 0)
        {
            throw new ArgumentException("El número de claves destruidas no puede ser negativo.", nameof(keysDestroyed));
        }

        return new ShreddingExecution(ShreddingExecutionId.From(Guid.CreateVersion7()))
        {
            UserId = userId,
            RequestId = requestId,
            ExecutedByUserId = executedByUserId,
            Verification = verification,
            KeysDestroyed = keysDestroyed,
            ExecutedAtUtc = occurredAtUtc,
            EvidenceNotes = evidenceNotes,
        };
    }
}
