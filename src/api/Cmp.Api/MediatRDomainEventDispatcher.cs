using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using MediatR;

namespace Cmp.Api;

/// <summary>
/// Despachador de eventos de dominio en memoria (Doc 01 §4.3): tras SaveChangesAsync
/// publica cada evento como notification de MediatR dentro del mismo scope.
/// </summary>
public sealed class MediatRDomainEventDispatcher(IPublisher publisher) : IDomainEventDispatcher
{
    public async Task DispatchAsync(
        IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
    {
        foreach (var domainEvent in domainEvents)
        {
            await publisher.Publish(
                new DomainEventNotification<IDomainEvent>(domainEvent), cancellationToken);
        }
    }
}

/// <summary>Wrapper INotification para eventos de dominio (despacho in-memory).</summary>
public sealed record DomainEventNotification<TEvent>(TEvent Event) : INotification
    where TEvent : IDomainEvent;
