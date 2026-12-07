namespace Cmp.BuildingBlocks.EventContracts;

/// <summary>
/// Puerto de publicación de eventos de integración (Doc 10 §4.3). Los módulos de
/// dominio y aplicación dependen SOLO de esta abstracción: el transporte es un
/// detalle de infraestructura reemplazable (PostgreSQL Outbox hoy, RabbitMQ mañana).
/// </summary>
public interface IEventPublisher
{
    /// <summary>
    /// Persiste el evento en el transporte transaccional actual (Outbox) dentro de
    /// la transacción de negocio en curso (constitution §11.5).
    /// </summary>
    Task PublishAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}

/// <summary>
/// Handler de eventos de integración en memoria entre módulos (Doc 01 §4.2).
/// </summary>
/// <typeparam name="TEvent">Tipo de evento suscrito.</typeparam>
public interface IEventHandler<in TEvent> where TEvent : IntegrationEventEnvelope
{
    /// <summary>Procesa el evento de forma idempotente (clave: EventId).</summary>
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Bus de eventos en memoria para consumo interno entre módulos (Doc 10 §4.3).
/// El despacho ocurre tras SaveChangesAsync, dentro del mismo scope y sin
/// transacciones propias (Doc 01 §4.3).
/// </summary>
public interface IEventBus
{
    /// <summary>Suscribe un handler para eventos de un tipo (consumo interno entre módulos).</summary>
    IDisposable Subscribe<TEvent>(IEventHandler<TEvent> handler)
        where TEvent : IntegrationEventEnvelope;

    /// <summary>Publica un evento ya persistido hacia los consumidores internos.</summary>
    Task PublishToSubscribersAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}
