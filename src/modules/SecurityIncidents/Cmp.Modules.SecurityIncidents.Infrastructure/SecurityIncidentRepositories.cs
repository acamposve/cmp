using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>Repositorio de incidentes (PostgreSQL, esquema cmp_security).</summary>
public sealed class SecurityIncidentRepository(SecurityIncidentsDbContext db) : ISecurityIncidentRepository
{
    public Task<SecurityIncident?> GetByIdAsync(SecurityIncidentId id, CancellationToken ct = default) =>
        db.Incidents.FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<SecurityIncident?> FindOpenByDedupeKeyAsync(string dedupeKey, CancellationToken ct = default) =>
        db.Incidents.FirstOrDefaultAsync(i =>
            i.DedupeKey == dedupeKey &&
            i.Status != IncidentStatus.Cerrado &&
            i.Status != IncidentStatus.Resuelto, ct);

    public async Task<IReadOnlyList<SecurityIncident>> ListAsync(IncidentListFilter filter, CancellationToken ct = default)
    {
        var query = db.Incidents.AsNoTracking().AsQueryable();

        if (filter.Status is { } status)
        {
            query = query.Where(i => i.Status == status);
        }

        if (filter.Severity is { } severity)
        {
            query = query.Where(i => i.Severity == severity);
        }

        if (filter.AffectedCompanyId is { } companyId)
        {
            query = query.Where(i => i.AffectedCompanyId == companyId);
        }

        return await query
            .OrderByDescending(i => i.DetectedAt)
            .Take(filter.Limit)
            .ToListAsync(ct);
    }

    public async Task AddAsync(SecurityIncident incident, CancellationToken ct = default) =>
        await db.Incidents.AddAsync(incident, ct);

    public async Task UpdateAsync(SecurityIncident incident, CancellationToken ct = default) =>
        await Task.FromResult(db.Incidents.Update(incident));
}
