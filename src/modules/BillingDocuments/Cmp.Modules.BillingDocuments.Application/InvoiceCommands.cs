using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

// ================================================================
// Comandos (Doc 08 §7.3). Registro y pago: CMP Admin. Anulación de
// factura Paid: exclusiva de CMP Admin Full (I-4, constitution §9.4).
// ================================================================

/// <summary>Registro de factura externa (CMP Admin, constitution §9.1). No activa
/// licencias (I-3): solo crea el registro Pending con sus ítems de cobertura.</summary>
public sealed record RegisterInvoiceCommand(
    Guid ActorId,
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    IReadOnlyList<InvoiceItemData> Items) : ICommand<Guid>;

/// <summary>Confirmación de pago (CMP Admin, constitution §9.3) con fecha efectiva.</summary>
public sealed record MarkInvoiceAsPaidCommand(
    Guid InvoiceId,
    DateTimeOffset PaidAt,
    Guid PerformedBy) : ICommand;

/// <summary>Anulación con motivo (constitution §9.4). Para facturas Paid exige
/// confirmación administrativa especial (actor CMP Admin Full, I-4).</summary>
public sealed record VoidInvoiceCommand(
    Guid InvoiceId,
    string Reason,
    Guid PerformedBy,
    bool SpecialAdministrativeConfirmation) : ICommand;

/// <summary>Creación de factura de reemplazo enlazada a la original anulada
/// (constitution §9.4, Doc 08 §2.3).</summary>
public sealed record ReplaceInvoiceCommand(
    Guid OriginalInvoiceId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    IReadOnlyList<InvoiceItemData> Items,
    Guid PerformedBy,
    string Reason) : ICommand<Guid>;

// ================================================================
// Consultas.
// ================================================================

public sealed record GetInvoiceByIdQuery(Guid InvoiceId) : IQuery<InvoiceResponse?>;

public sealed record ListInvoicesQuery(Guid? CompanyId) : IQuery<IReadOnlyList<InvoiceResponse>>;

public sealed record InvoiceResponse(
    Guid Id,
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    DateTimeOffset? PaidAt,
    string Status,
    // W4-T7b: documento PDF original de la factura (Doc 12); null si aún no se
    // subió. Cierra la brecha de contrato registrada en W4-T7 (visor PDF, Doc 16 §4.3).
    Guid? DocumentId,
    IReadOnlyList<InvoiceItemResponse> Items);

public sealed record InvoiceItemResponse(
    Guid Id,
    Guid SubscriptionId,
    Guid ModuleId,
    DateTimeOffset CoverageStartAt,
    DateTimeOffset CoverageEndAt);
