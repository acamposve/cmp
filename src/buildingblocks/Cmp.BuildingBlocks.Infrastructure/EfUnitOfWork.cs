using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Microsoft.EntityFrameworkCore;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Implementación EF Core de <see cref="IUnitOfWork"/> (W0-T3, Doc 10 §4.1):
/// persiste los cambios del DbContext del módulo emisor y encola los eventos de
/// dominio pendientes como IntegrationEventEnvelope en el Outbox dentro de la
/// MISMA transacción de negocio.
/// </summary>
public sealed class EfUnitOfWork(
    IEnumerable<DbContext> contexts,
    IOutboxWriter outbox) : IUnitOfWork
{
    public async Task<Result> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var dbContext in contexts)
        {
            if (!dbContext.ChangeTracker.HasChanges())
            {
                continue;
            }

            // 1. Eventos de dominio pendientes → Outbox (antes del commit, Doc 10 §4.1).
            var pendingEvents = CollectDomainEvents(dbContext);
            foreach (var domainEvent in pendingEvents)
            {
                await outbox.EnqueueAsync(ToIntegrationEnvelope(domainEvent), cancellationToken);
            }

            // 2. Persistencia de negocio.
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }

    private static IEnumerable<IDomainEvent> CollectDomainEvents(DbContext dbContext)
        => dbContext.ChangeTracker.Entries()
            .Where(entry => entry.Entity is AggregateRoot<Guid>)
            .Select(entry => (AggregateRoot<Guid>)entry.Entity)
            .SelectMany(aggregate => aggregate.DomainEvents);

    private static IntegrationEventEnvelope ToIntegrationEnvelope(IDomainEvent domainEvent)
        => new(
            EventId: domainEvent.EventId,
            EventType: domainEvent.GetType().Name,
            OccurredAtUtc: domainEvent.OccurredAtUtc,
            CompanyId: ExtractCompanyId(domainEvent),
            ProductId: null,
            SchemaVersion: "v1",
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: System.Text.Json.JsonSerializer.SerializeToDocument(domainEvent));

    private static Guid? ExtractCompanyId(IDomainEvent domainEvent)
        => domainEvent.GetType().GetProperty("CompanyId")?.GetValue(domainEvent) as Guid?;
}

/// <summary>
/// Escritor del Outbox vía ADO.NET sobre el NpgsqlDataSource (Doc 10 §4.1).
/// </summary>
public sealed class OutboxWriter(Npgsql.NpgsqlDataSource dataSource) : IOutboxWriter
{
    public async Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(
            """
            INSERT INTO cmp_events.outbox_messages
                (event_id, event_type, occurred_at, company_id, product_id,
                 schema_version, correlation_id, priority, payload, status)
            VALUES (@eventId, @eventType, @occurredAt, @companyId, @productId,
                    @schemaVersion, @correlationId, @priority, @payload::jsonb, 0)
            """);
        command.Parameters.AddWithValue("eventId", envelope.EventId);
        command.Parameters.AddWithValue("eventType", envelope.EventType);
        command.Parameters.AddWithValue("occurredAt", envelope.OccurredAtUtc);
        command.Parameters.AddWithValue("companyId", envelope.CompanyId ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("productId", envelope.ProductId ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("schemaVersion", envelope.SchemaVersion);
        command.Parameters.AddWithValue("correlationId", envelope.CorrelationId ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("priority", (short)envelope.Priority);
        command.Parameters.AddWithValue("payload", System.Text.Json.JsonSerializer.Serialize(envelope.Payload));
        await command.ExecuteNonQueryAsync(ct);
    }
}
