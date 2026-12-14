using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>Identificador UUID v7 del agregado Invoice (Doc 08 §2.1, ADR-0009).</summary>
public sealed record InvoiceId
{
    public Guid Value { get; }

    private InvoiceId(Guid value) => Value = value;

    public static InvoiceId New() => new(Guid.CreateVersion7());

    public static InvoiceId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El InvoiceId no puede ser Guid.Empty.", nameof(value))
            : new InvoiceId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>Identificador UUID v7 de la entidad InvoiceItem (Doc 08 §2.2).</summary>
public sealed record InvoiceItemId
{
    public Guid Value { get; }

    private InvoiceItemId(Guid value) => Value = value;

    public static InvoiceItemId New() => new(Guid.CreateVersion7());

    public static InvoiceItemId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El InvoiceItemId no puede ser Guid.Empty.", nameof(value))
            : new InvoiceItemId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>Identificador UUID v7 de la entidad InvoiceReplacement (Doc 08 §2.3).</summary>
public sealed record InvoiceReplacementId
{
    public Guid Value { get; }

    private InvoiceReplacementId(Guid value) => Value = value;

    public static InvoiceReplacementId New() => new(Guid.CreateVersion7());

    public static InvoiceReplacementId From(Guid value) =>
        value == Guid.Empty
            ? throw new ArgumentException("El InvoiceReplacementId no puede ser Guid.Empty.", nameof(value))
            : new InvoiceReplacementId(value);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// Estado de la factura externa (Doc 08 §2.4). La anulación conserva el registro
/// original intacto (constitution §9.4): no existe edición ni borrado.
/// </summary>
public enum InvoiceStatus
{
    Pending = 1,
    Paid = 2,

    /// <summary>Factura anulada (constitution §9.4). Anular no significa reembolsar.</summary>
    Anulada = 3,
}
