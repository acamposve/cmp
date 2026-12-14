using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Subscriptions.Application;
using Cmp.Modules.Subscriptions.Domain;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Subscriptions.Infrastructure;

/// <summary>Registro DI del módulo Subscriptions (Doc 01 §4.1).</summary>
public static class SubscriptionsModuleExtensions
{
    public static IServiceCollection AddSubscriptionsModule(this IServiceCollection services)
    {
        services.AddScoped<SubscriptionsDbContext>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<ISubscriptionsApi, SubscriptionsApi>();

        // ==== Handlers de comandos ====
        services.AddScoped<ICommandHandler<RegisterSubscriptionCommand, Guid>, RegisterSubscriptionCommandHandler>();
        services.AddScoped<ICommandHandler<UpdateSubscriptionScopeCommand>, UpdateSubscriptionScopeCommandHandler>();
        services.AddScoped<ICommandHandler<RenewSubscriptionCommand>, RenewSubscriptionCommandHandler>();
        services.AddScoped<ICommandHandler<CancelSubscriptionCommand>, CancelSubscriptionCommandHandler>();
        services.AddScoped<ICommandHandler<SuspendSubscriptionForDelinquencyCommand>, SuspendSubscriptionForDelinquencyCommandHandler>();
        services.AddScoped<ICommandHandler<ReactivateSubscriptionsCommand>, ReactivateSubscriptionsCommandHandler>();

        // ==== Handlers de consultas ====
        services.AddScoped<IQueryHandler<GetSubscriptionByIdQuery, SubscriptionResponse?>, GetSubscriptionByIdQueryHandler>();

        // ==== Jobs de ciclo de vida (Doc 07 §3, constitution §8.1-8.4) ====
        services.AddOptions<SubscriptionLifecycleOptions>()
            .BindConfiguration(SubscriptionLifecycleOptions.SectionName);
        services.AddScoped<SubscriptionLifecycleJob>();
        services.AddScoped<IQueryHandler<ListSubscriptionsQuery, IReadOnlyList<SubscriptionResponse>>, ListSubscriptionsQueryHandler>();

        return services;
    }
}
