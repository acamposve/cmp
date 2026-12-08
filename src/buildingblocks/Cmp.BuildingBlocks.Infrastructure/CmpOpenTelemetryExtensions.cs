using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Instrumentación OTel estándar de CMP (Doc 15 §4.1): métricas RED, trazas
/// distribuidas con propagación W3C traceparent + X-Correlation-Id, y logs
/// estructurados JSON sanitizados. Vive en Cmp.BuildingBlocks.Infrastructure y es
/// heredada por Cmp.Api y Cmp.Worker sin configuración por módulo.
/// </summary>
public static class CmpOpenTelemetryExtensions
{
    public static IServiceCollection AddCmpOpenTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName)
    {
        var otlpEndpoint = configuration["OpenTelemetry:OtlpEndpoint"];

        var resourceBuilder = ResourceBuilder.CreateDefault()
            .AddService(serviceName, serviceVersion: typeof(CmpOpenTelemetryExtensions).Assembly.GetName().Version?.ToString() ?? "1.0.0");

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(tracing => tracing
                .SetResourceBuilder(resourceBuilder)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource(serviceName)
                // Redactor de atributos de trazas: bloquea claves sensibles (constitution §14).
                .AddProcessor<TelemetryRedactionProcessor>()
                .AddOtlpExporter(exporter =>
                {
                    if (!string.IsNullOrEmpty(otlpEndpoint))
                    {
                        exporter.Endpoint = new Uri(otlpEndpoint);
                    }
                }))
            .WithMetrics(metrics => metrics
                .SetResourceBuilder(resourceBuilder)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter(exporter =>
                {
                    if (!string.IsNullOrEmpty(otlpEndpoint))
                    {
                        exporter.Endpoint = new Uri(otlpEndpoint);
                    }
                }));

        // Logs estructurados JSON con redactor (Doc 15 §4.1, regla 2: jamás datos
        // Restringidos ni PII; su presencia en claro es defecto bloqueante).
        services.AddOpenTelemetry()
            .WithLogging(logging => logging
                .SetResourceBuilder(resourceBuilder)
                .AddProcessor<TelemetryRedactionLogProcessor>()
                .AddOtlpExporter(exporter =>
                {
                    if (!string.IsNullOrEmpty(otlpEndpoint))
                    {
                        exporter.Endpoint = new Uri(otlpEndpoint);
                    }
                }));

        return services;
    }
}

/// <summary>
/// Processor de trazas que elimina atributos con claves sensibles antes de exportar.
/// </summary>
public sealed class TelemetryRedactionProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        foreach (var tag in activity.TagObjects.ToList())
        {
            if (TelemetryRedactor.IsSensitiveKey(tag.Key))
            {
                activity.SetTag(tag.Key, TelemetryRedactor.RedactedValue);
            }
        }
    }
}

/// <summary>
/// Processor de logs que redacta claves sensibles en atributos y en el mensaje
/// formateado (Doc 11 §3.1: mismo redactor que la auditoría).
/// </summary>
public sealed class TelemetryRedactionLogProcessor : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord logRecord)
    {
        if (logRecord.Attributes is { } attributes)
        {
            var redacted = attributes
                .Select(kvp => TelemetryRedactor.IsSensitiveKey(kvp.Key)
                    ? new KeyValuePair<string, object?>(kvp.Key, TelemetryRedactor.RedactedValue)
                    : kvp)
                .ToList();
            logRecord.Attributes = redacted;
        }

        // El mensaje formateado nunca debe contener el valor crudo de claves sensibles:
        // los behaviors de aplicación solo registran códigos de error estables (W0-T2).
        if (logRecord.FormattedMessage is { } message && ContainsSensitiveAssignment(message))
        {
            logRecord.FormattedMessage = TelemetryRedactor.Redact("token", message);
        }
    }

    private static bool ContainsSensitiveAssignment(string message)
        => message.Contains("password=", StringComparison.OrdinalIgnoreCase)
           || message.Contains("token=", StringComparison.OrdinalIgnoreCase)
           || message.Contains("secret=", StringComparison.OrdinalIgnoreCase)
           || message.Contains("authorization:", StringComparison.OrdinalIgnoreCase);
}
