using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>
/// Agregado Invoice (Doc 08 §2.1, constitution §9.1): registro de una factura
/// EXTERNA con sus ítems de cobertura. Multi-tenant (<see cref="ITenantEntity"/>,
/// RLS por company_id). Sin datos monetarios (constitution §2.2, ADR-0007).
/// </summary>
/// <remarks>
/// <para><b>Invariantes (Doc 08 §3):</b></para>
/// <list type="bullet">
/// <item>I-1: cero campos monetarios — CMP no es un sistema contable.</item>
/// <item>I-2: inmutabilidad — una factura registrada nunca se edita; toda corrección
/// exige anulación + factura de reemplazo enlazada.</item>
/// <item>I-3: la factura por sí sola nunca activa licencias; solo <see cref="MarkAsPaid"/>.</item>
/// <item>I-4: anular una factura Paid es exclusivo de CMP Admin Full (confirmación
/// administrativa especial); se valida en Application con el claim del JWT.</item>
/// <item>I-7: idempotencia de MarkAsPaid y Void; ref. externa duplicada → 409.</item>
/// </list>
/// </remarks>
public sealed class Invoice : AggregateRoot<InvoiceId>, ITenantEntity
{
    private readonly List<InvoiceItem> _items = [];

    public Guid CompanyId { get; private set; }

    /// <summary>Referencia del documento externo (constitution §9.1). Inmutable (I-2).</summary>
    public string ExternalDocumentRef { get; private set; } = null!;

    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset DueAt { get; private set; }

    /// <summary>Fecha efectiva de pago (constitution §9.3); solo con estado Paid.</summary>
    public DateTimeOffset? PaidAt { get; private set; }

    public InvoiceStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<InvoiceItem> Items => _items.AsReadOnly();

    /// <summary>Implementación de ITenantEntity (Doc 01 §5.1).</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    private Invoice(InvoiceId id) : base(id)
    {
    }

    /// <summary>
    /// Registra la factura externa (constitution §9.1). No activa licencias (I-3):
    /// emite únicamente el evento de dominio de registro.
    /// </summary>
    public static Invoice Register(
        Guid companyId,
        string externalDocumentRef,
        DateTimeOffset issuedAt,
        DateTimeOffset dueAt,
        IReadOnlyList<InvoiceItemData> items,
        DateTimeOffset occurredAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria (Doc 03 §4.1).", nameof(companyId));
        }

        if (string.IsNullOrWhiteSpace(externalDocumentRef))
        {
            throw new ArgumentException(
                "La referencia del documento externo es obligatoria (constitution §9.1).", nameof(externalDocumentRef));
        }

        if (dueAt <= issuedAt)
        {
            throw new ArgumentException(
                "El vencimiento debe ser posterior a la emisión (constitution §9.1).", nameof(dueAt));
        }

        if (items.Count == 0)
        {
            throw new ArgumentException(
                "La factura debe registrar al menos un ítem de cobertura (I-5, Doc 08 §3).", nameof(items));
        }

        var invoice = new Invoice(InvoiceId.New())
        {
            CompanyId = companyId,
            ExternalDocumentRef = externalDocumentRef.Trim(),
            IssuedAt = issuedAt,
            DueAt = dueAt,
            Status = InvoiceStatus.Pending,
            CreatedAt = occurredAtUtc,
        };

        foreach (var itemData in items)
        {
            invoice._items.Add(InvoiceItem.Create(
                invoice.Id, companyId, itemData.SubscriptionId, itemData.ModuleId,
                itemData.CoverageStartAt, itemData.CoverageEndAt));
        }

        invoice.AddDomainEvent(new InvoiceRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, companyId, invoice.Id.Value,
            invoice.ExternalDocumentRef, issuedAt, dueAt));

        return invoice;
    }

    /// <summary>
    /// Confirmación de pago (constitution §9.3, Doc 08 §2.4): único disparador de
    /// activación de licencias (I-3). Idempotente sobre factura ya Paid (I-7):
    /// no re-emite el evento con otra fecha.
    /// </summary>
    public void MarkAsPaid(DateTimeOffset paidAt, Guid performedBy)
    {
        if (Status == InvoiceStatus.Anulada)
        {
            throw new InvalidOperationException(
                "Una factura anulada no puede pagarse (constitution §9.4).");
        }

        if (Status == InvoiceStatus.Paid)
        {
            return; // Idempotente (I-7): no re-emite InvoicePaid.
        }

        Status = InvoiceStatus.Paid;
        PaidAt = paidAt;

        AddDomainEvent(new InvoicePaidDomainEvent(
            Guid.CreateVersion7(), paidAt, CompanyId, Id.Value, performedBy));
    }

    /// <summary>
    /// Anulación con motivo (constitution §9.4, Doc 08 §2.4): nunca edita la
    /// factura; conserva el original intacto. Idempotente sobre factura ya
    /// Anulada (I-7). La autorización (CMP Admin Full para Paid, I-4) la valida
    /// la Application con el claim del JWT; el dominio exige el motivo.
    /// </summary>
    public void Void(string reason, Guid performedBy, DateTimeOffset performedAt)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                "El motivo de la anulación es obligatorio (constitution §9.4).", nameof(reason));
        }

        if (performedBy == Guid.Empty)
        {
            throw new ArgumentException("El actor de la anulación es obligatorio.", nameof(performedBy));
        }

        if (Status == InvoiceStatus.Anulada)
        {
            return; // Idempotente (I-7).
        }

        Status = InvoiceStatus.Anulada;
        // El CHECK de Doc 02 §3.5 (paid_at solo con status='Paid') exige liberar la
        // fecha de pago al anular; la trazabilidad del pago queda en la auditoría.
        PaidAt = null;

        AddDomainEvent(new InvoiceVoidedDomainEvent(
            Guid.CreateVersion7(), performedAt, CompanyId, Id.Value, reason.Trim(), performedBy));
    }
}
