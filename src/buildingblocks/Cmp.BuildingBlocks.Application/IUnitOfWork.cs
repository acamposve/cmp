using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Puerto de unidad de trabajo. La implementación (EF Core + transacción RLS,
/// W0-T3) persiste cambios y encola eventos de integración en el Outbox dentro
/// de la MISMA transacción de negocio (Doc 10 §4.1).
/// </summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Persiste los cambios pendientes dentro de la transacción en curso.
    /// Los eventos de dominio pendientes de los agregados rastreados se traducen
    /// a IntegrationEventEnvelope y se encolan en el Outbox antes del commit.
    /// </summary>
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Despachador de eventos de dominio en memoria tras SaveChangesAsync (Doc 01 §4.3).
/// Los handlers no inician transacciones propias.
/// </summary>
public interface IDomainEventDispatcher
{
    Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken = default);
}
