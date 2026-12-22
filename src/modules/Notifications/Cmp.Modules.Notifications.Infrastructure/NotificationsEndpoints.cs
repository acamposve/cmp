using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Notifications.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Notifications (Doc 15 §6.2): preferencias operativas
/// e historial, exclusivos del CMP Admin (IsPlatformAdmin). Errores RFC 9457 con
/// X-Correlation-Id. Las preferencias JAMÁS afectan transaccionales críticas: un
/// intento de desactivar un tipo transaccional responde 400 y queda auditado.
/// </summary>
public static class NotificationsEndpoints
{
    public static IEndpointRouteBuilder MapNotificationsEndpoints(this IEndpointRouteBuilder app)
    {
        var notifications = app.MapGroup("/api/v1/notifications")
            .WithTags("Notifications");

        notifications.MapGet("/preferences", GetPreferencesAsync).RequireAuthorization();
        notifications.MapPut("/preferences", UpdatePreferenceAsync).RequireAuthorization();
        notifications.MapGet("/history", GetHistoryAsync).RequireAuthorization();

        return app;
    }

    private static ProblemHttpResult Problem403() =>
        TypedResults.Problem(statusCode: 403, title: "Forbidden",
            detail: "Solo el administrador de plataforma gestiona preferencias de notificaciones (Doc 15 §6.2).",
            type: "https://cmp.example.com/errors/notifications/only-platform-admin");

    private static bool IsPlatformAdmin(ITenantContextAccessor tenantAccessor) => tenantAccessor.Current.IsPlatformAdmin;

    private static async Task<IResult> GetPreferencesAsync(
        ITenantContextAccessor tenantAccessor,
        NotificationPreferenceService service,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var adminUserId = tenantAccessor.Current.UserId ?? Guid.Empty;
        var preferences = await service.ListAsync(adminUserId, ct);
        return TypedResults.Ok(preferences.Select(ToResponse).ToList());
    }

    private static async Task<IResult> UpdatePreferenceAsync(
        UpdatePreferenceRequest request,
        ITenantContextAccessor tenantAccessor,
        NotificationPreferenceService service,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var adminUserId = tenantAccessor.Current.UserId ?? Guid.Empty;
        try
        {
            var preference = await service.UpdateAsync(
                adminUserId, request.NotificationType, request.Channel, request.Enabled, adminUserId, ct);
            return TypedResults.Ok(ToResponse(preference));
        }
        catch (InvalidOperationException ex) when (ex.Message == Errors.OnlyOperationalConfigurable)
        {
            // Doc 15 §6.2: un intento de desactivar un tipo transaccional responde 400.
            return TypedResults.Problem(statusCode: 400, title: "Tipo no configurable",
                detail: "Las notificaciones transaccionales críticas son obligatorias y no desactivables (Doc 15 §5.1).",
                type: "https://cmp.example.com/errors/notifications/transactional-not-configurable");
        }
        catch (InvalidOperationException ex) when (ex.Message == Errors.InvalidChannel)
        {
            return TypedResults.Problem(statusCode: 400, title: "Canal no válido",
                detail: "El canal debe ser 'email' o 'internal'.",
                type: "https://cmp.example.com/errors/notifications/invalid-channel");
        }
    }

    private static async Task<IResult> GetHistoryAsync(
        [AsParameters] NotificationHistoryRequest request,
        ITenantContextAccessor tenantAccessor,
        INotificationMessageRepository repository,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var messages = await repository.ListRecentAsync(request.Limit, ct);
        return TypedResults.Ok(messages.Select(ToHistoryItem).ToList());
    }

    private static object ToResponse(NotificationPreference preference) => new
    {
        adminUserId = preference.AdminUserId,
        notificationType = preference.NotificationType,
        channel = preference.Channel.ToString(),
        enabled = preference.Enabled,
        updatedAt = preference.UpdatedAt,
    };

    private static object ToHistoryItem(NotificationMessage message) => new
    {
        notificationId = message.Id.Value,
        category = message.Category.ToString(),
        notificationType = message.NotificationType,
        channel = message.Channel.ToString(),
        companyId = message.CompanyId,
        recipientUserId = message.RecipientUserId,
        subject = message.Subject,
        status = message.Status.ToString(),
        attempts = message.Attempts,
        createdAt = message.CreatedAt,
        deliveredAt = message.DeliveredAt,
    };

    private sealed record NotificationHistoryRequest(int Limit = 50);

    private sealed record UpdatePreferenceRequest(string NotificationType, string Channel, bool Enabled);
}
