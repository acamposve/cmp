using Cmp.BuildingBlocks.EventContracts;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Bus de eventos internos en memoria (Doc 10 §4.3): publica cada Integration Event
/// ya persistido en el Outbox hacia los handlers suscritos. El Worker lo registra
/// para traducir eventos de dominio en comandos de otros módulos sin acoplar los
/// módulos entre sí.
/// </summary>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly IEnumerable<IEventHandler<IntegrationEventEnvelope>> _handlers;
    private readonly object _gate = new();
    private readonly List<Func<IntegrationEventEnvelope, CancellationToken, Task>> _subscriptions = [];

    public InMemoryEventBus(IEnumerable<IEventHandler<IntegrationEventEnvelope>> handlers)
        => _handlers = handlers;

    public IDisposable Subscribe<TEvent>(IEventHandler<TEvent> handler)
        where TEvent : IntegrationEventEnvelope
    {
        ArgumentNullException.ThrowIfNull(handler);

        Task Invoke(IntegrationEventEnvelope envelope, CancellationToken ct)
            => envelope is TEvent typed
                ? handler.HandleAsync(typed, ct)
                : Task.CompletedTask;

        lock (_gate)
        {
            _subscriptions.Add(Invoke);
        }

        return new Subscription(this, Invoke);
    }

    public async Task PublishToSubscribersAsync(
        IntegrationEventEnvelope envelope, CancellationToken ct = default)
    {
        foreach (var handler in _handlers)
        {
            await handler.HandleAsync(envelope, ct);
        }

        Func<IntegrationEventEnvelope, CancellationToken, Task>[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _subscriptions];
        }

        foreach (var subscription in snapshot)
        {
            await subscription(envelope, ct);
        }
    }

    private void Remove(Func<IntegrationEventEnvelope, CancellationToken, Task> subscription)
    {
        lock (_gate)
        {
            _subscriptions.Remove(subscription);
        }
    }

    private sealed class Subscription(
        InMemoryEventBus bus,
        Func<IntegrationEventEnvelope, CancellationToken, Task> subscription) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            bus.Remove(subscription);
        }
    }
}
