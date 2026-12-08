namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Evento de dominio inmutable emitido por un agregado (Doc 01 §4.1).
/// Se despacha en memoria tras SaveChangesAsync dentro del mismo scope;
/// todo efecto hacia otros módulos se materializa vía Transactional Outbox.
/// </summary>
public interface IDomainEvent
{
    /// <summary>Identificador único del evento, UUID v7 generado por la aplicación (constitution §24.1).</summary>
    Guid EventId { get; }

    /// <summary>Momento del hecho de negocio en UTC estricto (constitution §23.5).</summary>
    DateTimeOffset OccurredAtUtc { get; }
}
