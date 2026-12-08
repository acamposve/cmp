using System.Reflection;
using Cmp.BuildingBlocks.Domain;
using MediatR;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Behavior transaccional para comandos (W0-T2). Envuelve la ejecución del handler
/// en la unidad de trabajo: persiste cambios, encola eventos de integración en el
/// Outbox y despacha los IDomainEvent en memoria dentro de la misma transacción
/// (Doc 10 §4.1, Doc 01 §4.3). Las consultas no pasan por este behavior.
/// </summary>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(
    IUnitOfWork unitOfWork,
    IDomainEventDispatcher domainEventDispatcher)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly IDomainEventDispatcher _domainEventDispatcher = domainEventDispatcher;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // Marcador IBaseCommand: sin reflexión por request (W0-T3).
        if (request is not IBaseCommand)
        {
            return await next().ConfigureAwait(false);
        }

        var response = await next().ConfigureAwait(false);

        var result = ExtractResult(response);

        if (result is null || result.IsFailure)
        {
            // Fallo de negocio: no hay persistencia ni despacho de eventos.
            return response;
        }

        var saveResult = await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (saveResult.IsFailure)
        {
            return WrapFailure(saveResult.Error);
        }

        // Despacho en memoria de los eventos de dominio, dentro del mismo scope
        // y sin transacciones propias (Doc 01 §4.3).
        var pendingEvents = _unitOfWork switch
        {
            IHasPendingDomainEvents hasEvents => hasEvents.PendingDomainEvents,
            _ => []
        };

        if (pendingEvents.Count > 0)
        {
            await _domainEventDispatcher.DispatchAsync(pendingEvents, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private static Result? ExtractResult(TResponse response) => response switch
    {
        Result r => r,
        // Result<T>: se extrae el Result base vía reflexión (patrón del pipeline).
        _ when response is not null
            && response.GetType().IsGenericType
            && response.GetType().GetGenericTypeDefinition() == typeof(Result<>) => (Result?)(
            (bool)response.GetType().GetProperty("IsSuccess")!.GetValue(response)!
                ? Result.Success()
                : Result.Failure((Error)response.GetType().GetProperty("Error")!.GetValue(response)!)),
        _ => null
    };

    private static TResponse WrapFailure(Error error)
    {
        var responseType = typeof(TResponse);

        if (responseType == typeof(Result))
        {
            return (TResponse)(object)Result.Failure(error);
        }

        if (responseType.IsGenericType && responseType.GetGenericTypeDefinition() == typeof(Result<>))
        {
            var valueArgument = responseType.GetGenericArguments()[0];
            var failureMethod = typeof(Result)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethod)
                .MakeGenericMethod(valueArgument);

            return (TResponse)failureMethod.Invoke(null, [error])!;
        }

        throw new InvalidOperationException(
            $"El tipo de respuesta {responseType.Name} no es un Result soportado por UnitOfWorkBehavior.");
    }
}

/// <summary>
/// Contrato opcional que implementa la unidad de trabajo concreta para exponer los
/// eventos de dominio pendientes de los agregados rastreados (W0-T3 en Infrastructure).
/// </summary>
public interface IHasPendingDomainEvents
{
    /// <summary>Eventos de dominio pendientes de despacho en memoria.</summary>
    IReadOnlyCollection<IDomainEvent> PendingDomainEvents { get; }
}
