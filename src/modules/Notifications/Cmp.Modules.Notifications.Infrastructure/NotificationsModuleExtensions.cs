using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Infrastructure;
using Cmp.Modules.Notifications.PublicApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Notifications.Infrastructure;

/// <summary>
/// Registro DI del módulo Notifications (Doc 15 §5.1). El host (Cmp.Api/Worker)
/// configura el DbContext con TenantSessionInterceptor y llama a
/// AddNotificationsModule; el resolutor de Company Administrators y el proveedor
/// de entrega de correo se registran aparte (adaptadores del host).
/// </summary>
public static class NotificationsModuleExtensions
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services)
    {
        services.AddScoped<NotificationsDbContext>();
        services.AddScoped<INotificationMessageRepository, NotificationMessageRepository>();
        services.AddScoped<INotificationPreferenceRepository, NotificationPreferenceRepository>();
        services.AddScoped<NotificationService>();
        services.AddScoped<NotificationPreferenceService>();
        services.AddScoped<PublicApi.INotificationsApi, NotificationsApi>();

        // Puerto de entrega por correo por defecto: log estructurado sin PII
        // (Doc 15 §5.1 regla 6). El proveedor SMTP real se enchufa en despliegue.
        services.AddSingleton<IEmailDeliveryPort, LogEmailDeliveryPort>();

        return services;
    }
}

/// <summary>
/// Entrega de correos vía log estructurado (Doc 15 §5.1 regla 6): el contenido se
/// genera en el momento del envío y los registros referencian por UUID v7, sin PII.
/// El proveedor SMTP real se enchufa en despliegue sin tocar el módulo.
/// </summary>
public sealed partial class LogEmailDeliveryPort(ILogger<LogEmailDeliveryPort> logger) : IEmailDeliveryPort
{
    public Task DeliverAsync(Guid recipientUserId, string subject, string body, CancellationToken ct = default)
    {
        LogDelivered(logger, recipientUserId, subject);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "NOTIFICACIÓN entregada a {RecipientUserId}: {Subject}")]
    private static partial void LogDelivered(ILogger logger, Guid recipientUserId, string subject);
}
