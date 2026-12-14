using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>Evento de dominio: factura externa registrada (Doc 08 §7.2).</summary>
public sealed record InvoiceRegisteredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid InvoiceId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt) : IDomainEvent;

/// <summary>Confirmación de pago (constitution §9.3): único disparador de activación
/// de licencias (Doc 08 §3 I-3, Doc 07 §3.2 paso 4).</summary>
public sealed record InvoicePaidDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid InvoiceId,
    Guid PerformedBy) : IDomainEvent;

/// <summary>Anulación de factura (constitution §9.4): conserva el original; la
/// evaluación de huecos de cobertura la realiza la Application (Doc 08 §4).</summary>
public sealed record InvoiceVoidedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid InvoiceId,
    string Reason,
    Guid PerformedBy) : IDomainEvent;
