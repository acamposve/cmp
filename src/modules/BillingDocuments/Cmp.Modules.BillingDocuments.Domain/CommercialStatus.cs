namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>
/// Estado comercial calculado de una empresa (Doc 08 §5.1, constitution §10.1).
/// La prioridad es estricta: <see cref="EnMora"/> &gt; <see cref="Pendiente"/> &gt;
/// <see cref="AlDia"/> &gt; <see cref="SinActividad"/>.
/// </summary>
public enum CommercialStatus
{
    /// <summary>Existe al menos una factura Pending vencida (Doc 08 §5.2).</summary>
    EnMora = 1,

    /// <summary>Sin vencidas impagas, pero con deuda vigente no vencida.</summary>
    Pendiente = 2,

    /// <summary>Sin deuda pendiente y con suscripción/licencia activa.</summary>
    AlDia = 3,

    /// <summary>Sin deuda pendiente y sin actividad comercial vigente.</summary>
    SinActividad = 4,
}

/// <summary>Identificador UUID v7 de la fotografía diaria de estado comercial.</summary>
public sealed record CommercialStatusEvaluationId
{
    public Guid Value { get; }

    private CommercialStatusEvaluationId(Guid value) => Value = value;

    public static CommercialStatusEvaluationId New() => new(Guid.CreateVersion7());

    public static CommercialStatusEvaluationId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El CommercialStatusEvaluationId no puede ser Guid.Empty.", nameof(value))
            : new CommercialStatusEvaluationId(value);

    public override string ToString() => Value.ToString();
}
