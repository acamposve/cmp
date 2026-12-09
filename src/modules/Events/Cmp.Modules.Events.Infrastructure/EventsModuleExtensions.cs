using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Cmp.Modules.Events.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// Registro de servicios del módulo Events (Doc 01 §4.1). El host de composición
/// invoca AddEventsModule() y MapEventsEndpoints().
/// </summary>
public static class EventsModuleExtensions
{
    public static IServiceCollection AddEventsModule(this IServiceCollection services)
    {
        // ==== Contrato público ====
        services.AddScoped<PublicApi.IEventsApi, EventsApi>();

        // ==== Repositorios ====
        services.AddScoped<IOutboxMessageRepository, OutboxMessageRepository>();
        services.AddScoped<IWebhookSubscriptionRepository, WebhookSubscriptionRepository>();
        services.AddScoped<IWebhookDeliveryRepository, WebhookDeliveryRepository>();

        // ==== Secretos HMAC (Secret Manager, Doc 10 §5.1) ====
        services.AddSingleton<ISigningSecretResolver, InMemorySigningSecretResolver>();

        // ==== Jobs del Worker (Doc 10 §4.2, §5.2.1) ====
        services.AddScoped<OutboxDispatcherJob>();
        services.AddScoped<WebhookDeliveryJob>();

        return services;
    }
}
