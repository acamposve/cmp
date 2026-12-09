using System.Text;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// Envío HTTP del webhook firmado (Doc 10 §5.1-§5.2): timeout 10 s (Normal) o
/// 5 s (HighPriorityRevocation), cabeceras X-CMP-* obligatorias, sin logging de
/// secretos ni payloads (Doc 10 §5.1 regla 7).
/// </summary>
public sealed partial class WebhookHttpSender(HttpClient httpClient, ILogger<WebhookHttpSender> logger) : IWebhookHttpSender
{
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Webhook delivery failed: eventId={EventId}, httpStatus={HttpStatus}, errorCode={ErrorCode}")]
    private static partial void LogDeliveryFailed(ILogger logger, Guid eventId, int? httpStatus, string? errorCode);

    public async Task<WebhookHttpResult> SendAsync(WebhookSendRequest request, CancellationToken ct = default)
    {
        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var signature = WebhookSignatureCalculator.BuildSignatureHeader(
                timestamp, request.EventId, request.SchemaVersion, request.RawJsonBody, request.SigningSecret);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, request.TargetUrl)
            {
                Content = new StringContent(request.RawJsonBody, Encoding.UTF8, "application/json"),
            };

            // Cabeceras obligatorias (Doc 10 §5.1): firma, timestamp, eventId,
            // schemaVersion y correlación. Idempotency-Key = eventId.
            httpRequest.Headers.Add("X-CMP-Signature", signature);
            httpRequest.Headers.Add("X-CMP-Timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
            httpRequest.Headers.Add("X-CMP-Event-Id", request.EventId.ToString());
            httpRequest.Headers.Add("X-CMP-Event-Type", request.EventType);
            httpRequest.Headers.Add("X-CMP-Schema-Version", request.SchemaVersion);
            httpRequest.Headers.Add("X-CMP-Key-Id", "current");
            if (request.CorrelationId.HasValue)
            {
                httpRequest.Headers.Add("X-Correlation-Id", request.CorrelationId.Value.ToString());
            }

            httpRequest.Headers.Add("Idempotency-Key", request.EventId.ToString());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(request.Priority == EventPriority.HighPriorityRevocation
                ? TimeSpan.FromSeconds(5)
                : TimeSpan.FromSeconds(10));

            using var response = await httpClient.SendAsync(httpRequest, timeoutCts.Token);
            if (response.IsSuccessStatusCode)
            {
                return new WebhookHttpResult((int)response.StatusCode, null, false);
            }

            LogDeliveryFailed(logger, request.EventId, (int)response.StatusCode, null);
            return new WebhookHttpResult((int)response.StatusCode, null, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout del envío (no cancelación del host): error transitorio.
            return new WebhookHttpResult(null, "Timeout", true);
        }
        catch (HttpRequestException ex)
        {
            LogDeliveryFailed(logger, request.EventId, null, ex.GetType().Name);
            return new WebhookHttpResult(null, ex.GetType().Name, false);
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            LogDeliveryFailed(logger, request.EventId, null, ex.GetType().Name);
            return new WebhookHttpResult(null, ex.GetType().Name, false);
        }
    }
}
