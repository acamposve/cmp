using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>Registro DI del módulo BillingDocuments (Doc 01 §4.1).</summary>
public static class BillingDocumentsModuleExtensions
{
    public static IServiceCollection AddBillingDocumentsModule(this IServiceCollection services)
    {
        services.AddScoped<BillingDocumentsDbContext>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<ICommercialStatusEvaluationRepository, CommercialStatusEvaluationRepository>();
        services.AddScoped<IBillingDocumentsApi, BillingDocumentsApi>();

        // W3-T5: motor de estado comercial y consumo de eventos de factura
        // (evaluación bajo demanda en el Worker, Doc 08 §5.3).
        services.AddOptions<CommercialStatusOptions>()
            .BindConfiguration(CommercialStatusOptions.SectionName);
        services.AddScoped<CommercialStatusEvaluationJob>();
        services.AddScoped<IEventHandler<IntegrationEventEnvelope>, InvoiceCommercialStatusConsumer>();

        // Consumidor interno del evento SubscriptionRenewalRequested (Doc 08 §8.3).
        services.AddScoped<SubscriptionRenewalRequestedConsumer>();

        // ==== Handlers de comandos ====
        services.AddScoped<ICommandHandler<RegisterInvoiceCommand, Guid>, RegisterInvoiceCommandHandler>();
        services.AddScoped<ICommandHandler<MarkInvoiceAsPaidCommand>, MarkInvoiceAsPaidCommandHandler>();
        services.AddScoped<ICommandHandler<VoidInvoiceCommand>, VoidInvoiceCommandHandler>();
        services.AddScoped<ICommandHandler<ReplaceInvoiceCommand, Guid>, ReplaceInvoiceCommandHandler>();

        // ==== Handlers de consultas ====
        services.AddScoped<IQueryHandler<GetInvoiceByIdQuery, InvoiceResponse?>, GetInvoiceByIdQueryHandler>();
        services.AddScoped<IQueryHandler<ListInvoicesQuery, IReadOnlyList<InvoiceResponse>>, ListInvoicesQueryHandler>();

        return services;
    }
}
