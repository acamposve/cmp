namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Política de retención por categoría (Doc 11 §6.2, constitution §14: "La
/// retención será configurable por categoría"). Valores iniciales del Doc 11;
/// modificables solo por CMP Admin Full con registro <c>RetentionPolicyChanged</c>
/// (Before/After auditado, Doc 11 §5 regla 4).
/// </summary>
public sealed class AuditRetentionPolicy
{
    /// <summary>Retención inicial por categoría en meses (Doc 11 §6.2).</summary>
    public static readonly IReadOnlyDictionary<AuditCategory, int> InitialRetentionMonths =
        new Dictionary<AuditCategory, int>
        {
            [AuditCategory.Billing] = 120,        // 10 años: conservación fiscal/comercial.
            [AuditCategory.Security] = 60,        // 5 años: investigación de incidentes.
            [AuditCategory.Commercial] = 60,      // 5 años: historial comercial.
            [AuditCategory.Licenses] = 60,        // 5 años: cobertura y activaciones.
            [AuditCategory.Identity] = 36,        // 3 años: la PII vive en cmp_identity.
            [AuditCategory.Users] = 36,           // 3 años.
            [AuditCategory.Authorization] = 36,   // 3 años.
            [AuditCategory.System] = 12,          // 1 año: operativa del sistema.
        };

    private readonly Dictionary<AuditCategory, int> _monthsByCategory;

    public AuditRetentionPolicy(IReadOnlyDictionary<AuditCategory, int>? initial = null)
    {
        _monthsByCategory = initial is null
            ? new Dictionary<AuditCategory, int>(InitialRetentionMonths)
            : new Dictionary<AuditCategory, int>(initial);
    }

    public int GetRetentionMonths(AuditCategory category)
        => _monthsByCategory.TryGetValue(category, out var months)
            ? months
            : throw new KeyNotFoundException($"Sin política de retención para la categoría {category}.");

    /// <summary>
    /// Actualiza la retención de una categoría (solo CMP Admin Full, Doc 11 §6.3).
    /// Devuelve el evento <c>RetentionPolicyChanged</c> con Before/After para su
    /// registro auditado (Doc 11 §5 regla 4). La retención jamás puede fijarse
    /// por debajo de 1 mes (mínimo legal aplicable, Doc 11 §6.2 regla 4).
    /// </summary>
    public RetentionPolicyChanged SetRetentionMonths(AuditCategory category, int months)
    {
        if (months < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(months),
                "La retención no puede fijarse por debajo de 1 mes (Doc 11 §6.2 regla 4).");
        }

        var before = GetRetentionMonths(category);
        _monthsByCategory[category] = months;
        return new RetentionPolicyChanged(category, before, months, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Indica si la partición mensual correspondiente a <paramref name="monthStart"/>
    /// ha vencido según la retención de la categoría dominante de sus registros.
    /// La purga usa DETACH PARTITION, jamás DELETE (Doc 11 §6.2 regla 1).
    /// </summary>
    public bool IsPartitionExpired(AuditCategory category, DateOnly monthStart, DateTimeOffset nowUtc)
        => monthStart.AddMonths(GetRetentionMonths(category)) <= DateOnly.FromDateTime(nowUtc.UtcDateTime);
}

/// <summary>Evento de cambio de política de retención (Doc 11 §5 regla 4).</summary>
public sealed record RetentionPolicyChanged(
    AuditCategory Category,
    int PreviousMonths,
    int NewMonths,
    DateTimeOffset ChangedAtUtc);
