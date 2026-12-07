namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Interfaz marcadora obligatoria para toda entidad multi-tenant (Doc 01 §5.1).
/// <see cref="CompanyId"/> es el discriminador estricto de aislamiento; el valor
/// proviene siempre del contexto autenticado, nunca del frontend (constitution §4.2).
/// </summary>
public interface ITenantEntity
{
    /// <summary>Empresa propietaria de la entidad. Discriminador de RLS en PostgreSQL.
    /// Asignado por el backend desde el JWT contextual, nunca desde el frontend (constitution §4.2).</summary>
    Guid CompanyId { get; set; }
}
