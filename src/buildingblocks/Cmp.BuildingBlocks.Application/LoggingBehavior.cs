using MediatR;
using Microsoft.Extensions.Logging;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Behavior de logging estructurado con CorrelationId y tiempo de ejecución (W0-T2).
/// Garantiza que JAMÁS se serialicen payloads con datos restringidos o PII
/// (constitution §14, §17.1): solo se registran el nombre del tipo, el resultado
/// booleano de éxito/fallo y el código de error — nunca el mensaje ni el payload.
/// Usa delegados LoggerMessage generados en compilación (CA1848).
/// </summary>
public sealed partial class LoggingBehavior<TRequest, TResponse>(
    ILogger<LoggingBehavior<TRequest, TResponse>> logger,
    ICorrelationIdAccessor correlationIdAccessor)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger = logger;
    private readonly ICorrelationIdAccessor _correlationIdAccessor = correlationIdAccessor;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // Solo el nombre del tipo: nunca el payload del request (anti-PII, constitution §14).
        var requestName = typeof(TRequest).Name;
        var correlationId = _correlationIdAccessor.CorrelationId;

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var response = await next().ConfigureAwait(false);

            stopwatch.Stop();

            if (response is Result result)
            {
                if (result.IsSuccess)
                {
                    Log.Success(_logger, requestName, correlationId, stopwatch.ElapsedMilliseconds);
                }
                else
                {
                    // Solo el Code del error (estable, sin PII); nunca el Message (constitution §14).
                    Log.Failure(_logger, requestName, correlationId, stopwatch.ElapsedMilliseconds, result.Error.Code);
                }

                return response;
            }

            Log.Handled(_logger, requestName, correlationId, stopwatch.ElapsedMilliseconds);

            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            Log.Errored(_logger, ex, requestName, correlationId, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information,
            Message = "Handled {RequestName} (CorrelationId: {CorrelationId}) in {ElapsedMs} ms: Success")]
        public static partial void Success(ILogger logger, string requestName, Guid? correlationId, long elapsedMs);

        [LoggerMessage(Level = LogLevel.Warning,
            Message = "Handled {RequestName} (CorrelationId: {CorrelationId}) in {ElapsedMs} ms: Failure Code={ErrorCode}")]
        public static partial void Failure(ILogger logger, string requestName, Guid? correlationId, long elapsedMs, string errorCode);

        [LoggerMessage(Level = LogLevel.Information,
            Message = "Handled {RequestName} (CorrelationId: {CorrelationId}) in {ElapsedMs} ms")]
        public static partial void Handled(ILogger logger, string requestName, Guid? correlationId, long elapsedMs);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Failed {RequestName} (CorrelationId: {CorrelationId}) in {ElapsedMs} ms")]
        public static partial void Errored(ILogger logger, Exception ex, string requestName, Guid? correlationId, long elapsedMs);
    }
}

/// <summary>
/// Acceso al CorrelationId de la operación en curso (Doc 09 §6.3: se propaga en
/// logs, auditoría y respuestas HTTP). La implementación concreta vive en
/// Infrastructure (W0-T3); en pruebas se sustituye con un fake.
/// </summary>
public interface ICorrelationIdAccessor
{
    /// <summary>Identificador de correlación de la operación, o null si no hay contexto HTTP.</summary>
    Guid? CorrelationId { get; }
}
