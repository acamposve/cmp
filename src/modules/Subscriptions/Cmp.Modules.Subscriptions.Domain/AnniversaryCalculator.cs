namespace Cmp.Modules.Subscriptions.Domain;

/// <summary>
/// Cálculo de aniversarios y fin de mes (Doc 07 §3.3, constitution §8.1 y §23.5):
/// el <c>anniversary_day</c> (1–31) se fija con el día de la primera activación y
/// jamás se altera. El próximo vencimiento se calcula en la Zona Horaria Comercial
/// Oficial y se persiste en UTC <c>timestamptz</c>.
/// </summary>
public static class AnniversaryCalculator
{
    /// <summary>Días de antelación con los que se genera la renovación anticipada (constitution §8.3).</summary>
    public const int RenewalLeadDays = 15;

    /// <summary>
    /// Calcula el próximo vencimiento de cobertura respetando el aniversario y la
    /// Zona Horaria Comercial Oficial (Secciones 8.1 y 23.5). Día 31 en mes de 30
    /// vence el último día del mes; el aniversario registrado nunca cambia.
    /// </summary>
    public static DateTimeOffset NextCoverageEnd(
        int anniversaryDay, DateTimeOffset from, TimeZoneInfo commercialTz)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(anniversaryDay, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(anniversaryDay, 31);

        var local = TimeZoneInfo.ConvertTime(from, commercialTz);
        var target = new DateTime(local.Year, local.Month, 1, 23, 59, 59, DateTimeKind.Unspecified)
            .AddMonths(1);
        var day = Math.Min(anniversaryDay, DateTime.DaysInMonth(target.Year, target.Month));
        var localEnd = new DateTime(target.Year, target.Month, day, 23, 59, 59, DateTimeKind.Unspecified);
        return new DateTimeOffset(localEnd, commercialTz.GetUtcOffset(localEnd));
    }

    /// <summary>
    /// Indica si la suscripción está dentro de la ventana de generación anticipada
    /// de renovaciones: <c>coverage_end_at - now &lt;= 15 días</c> evaluado en la
    /// Zona Horaria Comercial Oficial (Doc 07 §3.2 paso 1).
    /// </summary>
    public static bool IsRenewalWindowOpen(DateTimeOffset coverageEndUtc, DateTimeOffset nowUtc, TimeZoneInfo commercialTz)
    {
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, commercialTz);
        var localEnd = TimeZoneInfo.ConvertTime(coverageEndUtc, commercialTz);
        var daysRemaining = (localEnd.Date - localNow.Date).TotalDays;
        return daysRemaining <= RenewalLeadDays;
    }
}
