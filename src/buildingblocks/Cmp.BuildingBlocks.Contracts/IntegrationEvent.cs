namespace Cmp.BuildingBlocks.Contracts;

/// <summary>
/// Base de los eventos de integración en memoria entre módulos (Doc 01 §4.2).
/// Los records concretos se definen en el PublicApi del módulo emisor y comparten
/// los mismos contratos que los eventos del Outbox (Doc 10 §2.3, regla 4).
/// </summary>
public abstract record IntegrationEvent
{
    /// <summary>Identificador único del evento, UUID v7 generado por la aplicación (constitution §24.1).</summary>
    public Guid EventId { get; init; }

    /// <summary>Momento del hecho de negocio en UTC ISO 8601 (constitution §23.5). Inmutable ante reintentos.</summary>
    public DateTimeOffset OccurredAtUtc { get; init; }
}
