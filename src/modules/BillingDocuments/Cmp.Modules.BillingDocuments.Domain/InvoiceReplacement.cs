using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>
/// Trazabilidad de anulación con reemplazo (Doc 08 §2.3, constitution §9.4):
/// enlaza la factura original anulada con su factura de reemplazo. Relación 1:1
/// por original (índice único <c>ux_invoice_replacements_original</c>, Doc 02 §3.5):
/// una factura anulada se reemplaza exactamente una vez.
/// </summary>
public sealed class InvoiceReplacement : Entity<InvoiceReplacementId>
{
    public InvoiceId OriginalInvoiceId { get; private set; } = null!;
    public InvoiceId ReplacementInvoiceId { get; private set; } = null!;

    /// <summary>Motivo obligatorio de la corrección (constitution §9.4).</summary>
    public string Reason { get; private set; } = null!;

    /// <summary>Actor obligatorio de la corrección (constitution §9.4).</summary>
    public Guid PerformedBy { get; private set; }

    public DateTimeOffset PerformedAt { get; private set; }

    private InvoiceReplacement(InvoiceReplacementId id) : base(id)
    {
    }

    /// <summary>Crea el enlace original → reemplazo con motivo y actor obligatorios.</summary>
    public static InvoiceReplacement Link(
        InvoiceId originalInvoiceId,
        InvoiceId replacementInvoiceId,
        string reason,
        Guid performedBy,
        DateTimeOffset performedAt)
    {
        if (originalInvoiceId == replacementInvoiceId)
        {
            throw new ArgumentException(
                "Una factura no puede reemplazarse a sí misma (Doc 02 §3.5).", nameof(replacementInvoiceId));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                "El motivo del reemplazo es obligatorio (constitution §9.4).", nameof(reason));
        }

        if (performedBy == Guid.Empty)
        {
            throw new ArgumentException("El actor de la corrección es obligatorio (constitution §9.4).", nameof(performedBy));
        }

        return new InvoiceReplacement(InvoiceReplacementId.New())
        {
            OriginalInvoiceId = originalInvoiceId,
            ReplacementInvoiceId = replacementInvoiceId,
            Reason = reason.Trim(),
            PerformedBy = performedBy,
            PerformedAt = performedAt,
        };
    }
}
