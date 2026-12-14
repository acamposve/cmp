namespace Cmp.Modules.BillingDocuments.Domain;

/// <summary>Datos de entrada para registrar un ítem de cobertura (Doc 08 §2.2).</summary>
public sealed record InvoiceItemData(
    Guid SubscriptionId,
    Guid ModuleId,
    DateTimeOffset CoverageStartAt,
    DateTimeOffset CoverageEndAt);
