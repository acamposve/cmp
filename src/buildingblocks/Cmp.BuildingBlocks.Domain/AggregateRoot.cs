namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Raíz de agregado: entidad con colección de eventos de dominio. Los eventos se
/// despachan en memoria tras SaveChangesAsync (Doc 01 §4.3) y todo efecto hacia
/// otros módulos se materializa en el Transactional Outbox (Doc 10 §4.1).
/// </summary>
/// <typeparam name="TId">Tipo del identificador del agregado.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>
    where TId : notnull
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>Eventos de dominio pendientes (solo lectura externa).</summary>
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected AggregateRoot(TId id) : base(id)
    {
    }

    /// <summary>Registra un evento de dominio pendiente de despacho.</summary>
    protected void AddDomainEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    /// <summary>Limpia los eventos pendientes; lo invoca la infraestructura tras el despacho.</summary>
    public void ClearDomainEvents() => _domainEvents.Clear();
}
