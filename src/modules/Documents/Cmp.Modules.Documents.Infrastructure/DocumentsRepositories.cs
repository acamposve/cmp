using Cmp.Modules.Documents.Application;
using Cmp.Modules.Documents.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>Repositorio de metadatos de documentos (Doc 12 §2.2).</summary>
public sealed class DocumentMetadataRepository(DocumentsDbContext dbContext) : IDocumentMetadataRepository
{
    public async Task AddAsync(DocumentMetadata document, CancellationToken ct = default) =>
        await dbContext.Documents.AddAsync(document, ct);

    public async Task<DocumentMetadata?> FindByIdAsync(DocumentId id, CancellationToken ct = default) =>
        await dbContext.Documents.FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task SaveChangesAsync(CancellationToken ct = default) =>
        await dbContext.SaveChangesAsync(ct);

    /// <summary>W4-T7b: metadatos vigentes de la empresa (RLS + filtro explícito), más recientes primero.</summary>
    public async Task<IReadOnlyList<DocumentMetadata>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default) =>
        await dbContext.Documents
            .Where(d => d.CompanyId == companyId && d.Status != DocumentStatus.PhysicallyDeleted)
            .OrderByDescending(d => d.CreatedAt)
            .Take(500)
            .ToListAsync(ct);
}

/// <summary>Repositorio de cuotas de almacenamiento (Doc 12 §4.4).</summary>
public sealed class CompanyStorageQuotaRepository(DocumentsDbContext dbContext) : ICompanyStorageQuotaRepository
{
    public async Task<CompanyStorageQuota?> FindByCompanyIdAsync(Guid companyId, CancellationToken ct = default)
    {
        var quota = await dbContext.Quotas.FirstOrDefaultAsync(q => q.CompanyId == companyId, ct);
        if (quota is not null)
        {
            return quota;
        }

        // Respaldo con SQL crudo sobre la misma conexión: fija el contexto RLS de
        // sesión (el comando crudo no pasa por el TenantSessionInterceptor de EF,
        // Doc 01 §5.4) y evita el tracker de EF.
        var connection = dbContext.Database.GetDbConnection();
        var wasOpen = connection.State == System.Data.ConnectionState.Open;
        if (!wasOpen)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var setContext = connection.CreateCommand();
            setContext.CommandText = "SELECT set_config('app.current_company_id', @company_id::text, false)";
            setContext.Parameters.Add(new NpgsqlParameter(
                "company_id", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = companyId });
            await setContext.ExecuteScalarAsync(ct);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT quota_limit_bytes, used_bytes, last_alert_threshold
                FROM cmp_documents.company_storage_quotas WHERE company_id = @company_id
                """;
            command.Parameters.Add(new NpgsqlParameter(
                "company_id", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = companyId });
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return null;
            }

            return CompanyStorageQuota.Rehydrate(
                companyId,
                reader.GetInt64(0),
                reader.GetInt64(1),
                Enum.Parse<QuotaAlertThreshold>(reader.GetString(2)));
        }
        finally
        {
            if (!wasOpen)
            {
                await connection.CloseAsync();
            }
        }
    }

    public async Task AddAsync(CompanyStorageQuota quota, CancellationToken ct = default) =>
        await dbContext.Quotas.AddAsync(quota, ct);

    public async Task SaveChangesAsync(CancellationToken ct = default) =>
        await dbContext.SaveChangesAsync(ct);

    public async Task EnsureQuotaRowAsync(Guid companyId, long defaultLimitBytes, CancellationToken ct = default)
    {
        var connection = dbContext.Database.GetDbConnection();
        var wasOpen = connection.State == System.Data.ConnectionState.Open;
        if (!wasOpen)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            // Fija el contexto RLS de sesión (el comando ADO.NET crudo no pasa por
            // el TenantSessionInterceptor de EF, Doc 01 §5.4).
            await using var setContext = connection.CreateCommand();
            setContext.CommandText = "SELECT set_config('app.current_company_id', @company_id::text, false)";
            setContext.Parameters.Add(new NpgsqlParameter(
                "company_id", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = companyId });
            await setContext.ExecuteScalarAsync(ct);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO cmp_documents.company_storage_quotas (company_id, quota_limit_bytes, used_bytes, last_alert_threshold)
                VALUES (@company_id, @quota_limit, 0, 'None')
                ON CONFLICT (company_id) DO NOTHING
                """;
            command.Parameters.Add(new NpgsqlParameter(
                "company_id", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = companyId });
            command.Parameters.Add(new NpgsqlParameter(
                "quota_limit", NpgsqlTypes.NpgsqlDbType.Bigint)
            { Value = defaultLimitBytes });
            await command.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            if (!wasOpen)
            {
                await connection.CloseAsync();
            }
        }
    }
}
