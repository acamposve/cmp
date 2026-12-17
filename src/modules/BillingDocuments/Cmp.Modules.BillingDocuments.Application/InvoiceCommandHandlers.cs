using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>
/// Actor de sistema determinista para operaciones sin usuario humano (Doc 11 §3.1).
/// </summary>
internal static class BillingDocumentsSystemActor
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000003");
}

/// <summary>
/// Registro de factura externa (CMP Admin, constitution §9.1, Doc 08 §7.3):
/// crea el registro Pending con ítems de cobertura. NO activa licencias (I-3).
/// Rechaza referencias externas duplicadas vigentes por empresa (I-7 → 409).
/// </summary>
public sealed class RegisterInvoiceCommandHandler(
    IInvoiceRepository repository,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<RegisterInvoiceCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterInvoiceCommand command, CancellationToken cancellationToken)
    {
        if (await repository.GetByExternalRefAsync(command.CompanyId, command.ExternalDocumentRef, cancellationToken)
                is not null)
        {
            return Result.Failure<Guid>(Error.Conflict(
                "BillingDocuments.ExternalRefDuplicate",
                "Ya existe una factura vigente con esa referencia externa para la empresa (constitution §9.1)."));
        }

        var now = clock.UtcNow;
        Invoice invoice;
        try
        {
            invoice = Invoice.Register(
                command.CompanyId, command.ExternalDocumentRef, command.IssuedAt, command.DueAt,
                command.Items, now);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure<Guid>(Error.Validation("BillingDocuments.Validation", ex.Message));
        }

        await repository.AddAsync(invoice, cancellationToken);

        // Evento canónico InvoiceRegistered (Doc 08 §7.2, contrato v1) en la misma
        // transacción del registro, para el motor de mora y consumidores externos.
        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "InvoiceRegistered",
            OccurredAtUtc: now,
            CompanyId: invoice.CompanyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = invoice.CompanyId,
                invoiceId = invoice.Id.Value,
                externalDocumentRef = invoice.ExternalDocumentRef,
                issuedAt = invoice.IssuedAt,
                dueAt = invoice.DueAt,
            })), cancellationToken);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Billing,
            AuditEventActorType.User,
            command.ActorId,
            command.CompanyId,
            "billing.invoices.register",
            "Invoice",
            invoice.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                externalDocumentRef = invoice.ExternalDocumentRef,
                itemCount = invoice.Items.Count,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(invoice.Id.Value);
    }
}

/// <summary>
/// Confirmación de pago (CMP Admin, constitution §9.3, Doc 08 §7.3): marca la
/// factura como Paid con la fecha efectiva y emite InvoicePaid, único disparador
/// de activación de licencias (I-3, Doc 07 §3.2 paso 4). Idempotente (I-7).
/// </summary>
public sealed class MarkInvoiceAsPaidCommandHandler(
    IInvoiceRepository repository,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<MarkInvoiceAsPaidCommand>
{
    public async Task<Result> Handle(MarkInvoiceAsPaidCommand command, CancellationToken cancellationToken)
    {
        var invoice = await repository.GetByIdAsync(InvoiceId.From(command.InvoiceId), cancellationToken);
        if (invoice is null)
        {
            return Result.Failure(Error.NotFound(
                "BillingDocuments.NotFound", "Factura no encontrada."));
        }

        if (invoice.Status == InvoiceStatus.Paid)
        {
            return Result.Failure(Error.Conflict(
                "BillingDocuments.AlreadyPaid",
                "La factura ya está pagada (constitution §9.3)."));
        }

        if (invoice.Status == InvoiceStatus.Anulada)
        {
            return Result.Failure(Error.Conflict(
                "BillingDocuments.VoidedNotPayable",
                "Una factura anulada no puede pagarse (constitution §9.4)."));
        }

        invoice.MarkAsPaid(command.PaidAt, command.PerformedBy);

        // Evento canónico InvoicePaid (constitution §9.3, Doc 10 §2.3): único
        // disparador de activación de licencias (I-3, Doc 07 §3.2 paso 4).
        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "InvoicePaid",
            OccurredAtUtc: clock.UtcNow,
            CompanyId: invoice.CompanyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = invoice.CompanyId,
                invoiceId = invoice.Id.Value,
                performedBy = command.PerformedBy,
            })), cancellationToken);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Billing,
            AuditEventActorType.User,
            command.PerformedBy,
            invoice.CompanyId,
            "billing.invoices.mark-as-paid",
            "Invoice",
            invoice.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new { paidAt = command.PaidAt }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Anulación de factura (constitution §9.4, Doc 08 §4.3): anula el registro con
/// motivo obligatorio, conserva el original intacto y evalúa los huecos de
/// cobertura en la MISMA transacción (Outbox transaccional, §11.5). Si existe
/// hueco para una suscripción, emite InvoiceVoidedCoverageGap para que Licenses
/// suspenda las licencias Active descubiertas (Push Revocation, §11.8).
/// </summary>
public sealed class VoidInvoiceCommandHandler(
    IInvoiceRepository repository,
    IOutboxWriter outbox,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<VoidInvoiceCommand>
{
    public async Task<Result> Handle(VoidInvoiceCommand command, CancellationToken cancellationToken)
    {
        var invoice = await repository.GetByIdAsync(InvoiceId.From(command.InvoiceId), cancellationToken);
        if (invoice is null)
        {
            return Result.Failure(Error.NotFound(
                "BillingDocuments.NotFound", "Factura no encontrada."));
        }

        if (invoice.Status == InvoiceStatus.Anulada)
        {
            return Result.Failure(Error.Conflict(
                "BillingDocuments.AlreadyVoided",
                "La factura ya está anulada (constitution §9.4)."));
        }

        // I-4 (constitution §9.4): anular una factura Paid exige confirmación
        // administrativa especial (CMP Admin Full con step-up MFA, Doc 05 §3.1).
        if (invoice.Status == InvoiceStatus.Paid && !command.SpecialAdministrativeConfirmation)
        {
            return Result.Failure(Error.Forbidden(
                "BillingDocuments.SpecialConfirmationRequired",
                "Anular una factura pagada exige confirmación administrativa especial de CMP Admin Full (constitution §9.4)."));
        }

        var now = clock.UtcNow;
        var wasPaid = invoice.Status == InvoiceStatus.Paid;
        invoice.Void(command.Reason, command.PerformedBy, now);

        // Evaluación de huecos SOLO si la factura anulada era Paid (Doc 08 §4.1):
        // una factura Pending jamás sustentó cobertura, por lo que su anulación
        // no descubre ningún período. Solo las OTRAS facturas Paid cubren.
        var gaps = new List<CoverageGap>();
        if (wasPaid)
        {
            var subscriptionIds = invoice.Items.Select(i => i.SubscriptionId).Distinct().ToList();
            var paidItems = await repository.ListPaidItemsBySubscriptionsAsync(subscriptionIds, cancellationToken);
            // La factura que se está anulando aún puede figurar como Paid en BD hasta
            // el commit; sus propios ítems no pueden considerarse cobertura vigente
            // (solo OTRAS facturas Paid cubren, Doc 08 §4.3).
            var otherPaidItems = paidItems
                .Where(item => item.InvoiceId != invoice.Id)
                .ToList();
            gaps.AddRange(CoverageGapDetector.DetectCoverageGaps(invoice, otherPaidItems, now));
        }

        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: gaps.Count > 0 ? "InvoiceVoidedCoverageGap" : "InvoiceVoided",
            OccurredAtUtc: now,
            CompanyId: invoice.CompanyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: gaps.Count > 0 ? EventPriority.HighPriorityRevocation : EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = invoice.CompanyId,
                invoiceId = invoice.Id.Value,
                reason = command.Reason.Trim(),
                coverageGaps = gaps.Select(g => new
                {
                    subscriptionId = g.SubscriptionId,
                    moduleId = g.ModuleId,
                    start = g.Start,
                    end = g.End,
                }),
            })), cancellationToken);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Billing,
            AuditEventActorType.User,
            command.PerformedBy,
            invoice.CompanyId,
            "billing.invoices.void",
            "Invoice",
            invoice.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                reason = command.Reason.Trim(),
                specialConfirmation = command.SpecialAdministrativeConfirmation,
                coverageGapCount = gaps.Count,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Creación de factura de reemplazo enlazada (constitution §9.4, Doc 08 §2.3):
/// exige que la original esté Anulada y sin reemplazo previo (1:1, Doc 02 §3.5).
/// Crea la factura nueva y el enlace InvoiceReplacement con motivo y actor.
/// </summary>
public sealed class ReplaceInvoiceCommandHandler(
    IInvoiceRepository repository,
    IAuditRecorder audit,
    IClock clock)
    : ICommandHandler<ReplaceInvoiceCommand, Guid>
{
    public async Task<Result<Guid>> Handle(ReplaceInvoiceCommand command, CancellationToken cancellationToken)
    {
        var original = await repository.GetByIdAsync(InvoiceId.From(command.OriginalInvoiceId), cancellationToken);
        if (original is null)
        {
            return Result.Failure<Guid>(Error.NotFound("BillingDocuments.NotFound", "Factura original no encontrada."));
        }

        if (original.Status != InvoiceStatus.Anulada)
        {
            return Result.Failure<Guid>(Error.Conflict(
                "BillingDocuments.ReplaceRequiresVoided",
                "Solo una factura anulada admite reemplazo (constitution §9.4)."));
        }

        if (await repository.GetReplacementByOriginalAsync(original.Id, cancellationToken) is not null)
        {
            return Result.Failure<Guid>(Error.Conflict(
                "BillingDocuments.AlreadyReplaced",
                "La factura anulada ya tiene un reemplazo enlazado (Doc 02 §3.5)."));
        }

        if (await repository.GetByExternalRefAsync(original.CompanyId, command.ExternalDocumentRef, cancellationToken)
                is not null)
        {
            return Result.Failure<Guid>(Error.Conflict(
                "BillingDocuments.ExternalRefDuplicate",
                "Ya existe una factura vigente con esa referencia externa para la empresa (constitution §9.1)."));
        }

        var now = clock.UtcNow;
        Invoice replacement;
        try
        {
            replacement = Invoice.Register(
                original.CompanyId, command.ExternalDocumentRef, command.IssuedAt, command.DueAt,
                command.Items, now);
        }
        catch (ArgumentException ex)
        {
            return Result.Failure<Guid>(Error.Validation("BillingDocuments.Validation", ex.Message));
        }

        await repository.AddAsync(replacement, cancellationToken);
        await repository.AddReplacementAsync(InvoiceReplacement.Link(
            original.Id, replacement.Id, command.Reason, command.PerformedBy, now), cancellationToken);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Billing,
            AuditEventActorType.User,
            command.PerformedBy,
            original.CompanyId,
            "billing.invoices.replace",
            "Invoice",
            replacement.Id.Value,
            null,
            JsonSerializer.SerializeToDocument(new
            {
                originalInvoiceId = original.Id.Value,
                externalDocumentRef = replacement.ExternalDocumentRef,
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), cancellationToken);

        return Result.Success(replacement.Id.Value);
    }
}
