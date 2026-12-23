using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>Consulta: factura por Id (RLS: 404 cross-tenant).</summary>
public sealed class GetInvoiceByIdQueryHandler(IInvoiceRepository repository)
    : IQueryHandler<GetInvoiceByIdQuery, InvoiceResponse?>
{
    public async Task<Result<InvoiceResponse?>> Handle(GetInvoiceByIdQuery query, CancellationToken cancellationToken)
    {
        var invoice = await repository.GetByIdAsync(InvoiceId.From(query.InvoiceId), cancellationToken);
        return Result.Success<InvoiceResponse?>(invoice is null ? null : ToResponse(invoice));
    }

    internal static InvoiceResponse ToResponse(Invoice invoice) => new(
        invoice.Id.Value,
        invoice.CompanyId,
        invoice.ExternalDocumentRef,
        invoice.IssuedAt,
        invoice.DueAt,
        invoice.PaidAt,
        invoice.Status.ToString(),
        null, // W4-T7b: documentId — el módulo Documents lo vincula por externalDocumentRef (Doc 12).
        invoice.Items.Select(i => new InvoiceItemResponse(
            i.Id.Value, i.SubscriptionId, i.ModuleId, i.CoverageStartAt, i.CoverageEndAt)).ToList());
}

/// <summary>Listado de facturas: propias para la empresa; todas para CMP Admin.</summary>
public sealed class ListInvoicesQueryHandler(IInvoiceRepository repository)
    : IQueryHandler<ListInvoicesQuery, IReadOnlyList<InvoiceResponse>>
{
    public async Task<Result<IReadOnlyList<InvoiceResponse>>> Handle(
        ListInvoicesQuery query, CancellationToken cancellationToken)
    {
        var invoices = query.CompanyId is null
            ? await repository.ListAllAsync(cancellationToken)
            : await repository.ListByCompanyAsync(query.CompanyId.Value, cancellationToken);
        IReadOnlyList<InvoiceResponse> responses = invoices.Select(ToResponse).ToList();
        return Result.Success(responses);
    }

    private static InvoiceResponse ToResponse(Invoice invoice) => new(
        invoice.Id.Value,
        invoice.CompanyId,
        invoice.ExternalDocumentRef,
        invoice.IssuedAt,
        invoice.DueAt,
        invoice.PaidAt,
        invoice.Status.ToString(),
        null, // W4-T7b: documentId — el módulo Documents lo vincula por externalDocumentRef (Doc 12).
        invoice.Items.Select(i => new InvoiceItemResponse(
            i.Id.Value, i.SubscriptionId, i.ModuleId, i.CoverageStartAt, i.CoverageEndAt)).ToList());
}
