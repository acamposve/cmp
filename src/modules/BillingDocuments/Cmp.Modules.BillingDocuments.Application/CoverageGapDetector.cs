using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>Hueco de cobertura detectado para una suscripción (Doc 08 §4).</summary>
public sealed record CoverageGap(
    Guid SubscriptionId,
    Guid ModuleId,
    DateTimeOffset Start,
    DateTimeOffset End);

/// <summary>
/// Detector de huecos de cobertura (Doc 08 §4.2, constitution §9.4): al anular una
/// factura, calcula los intervalos de cobertura que quedan descubiertos para cada
/// ítem de la factura anulada, tras excluir la factura anulada del universo válido.
/// </summary>
/// <remarks>
/// <para><b>Regla clave (Doc 08 §4.1):</b> solo las facturas en estado <b>Paid</b>
/// (no anuladas) sustentan cobertura activa. Una factura Pending impaga no cubre
/// ninguna licencia activa (constitution §8.2, invariante I-3).</para>
/// <para>La intersección se evalúa en semi-abierto [a, b): dos períodos [a, b) y
/// [b, c) son contiguos y NO dejan hueco (Doc 08 §4.2).</para>
/// </remarks>
public static class CoverageGapDetector
{
    /// <summary>
    /// Calcula los intervalos de cobertura que quedan descubiertos para cada ítem
    /// de la factura anulada, tras excluir la factura anulada del universo válido.
    /// </summary>
    /// <param name="voidedInvoice">Factura anulada cuyos ítems se evalúan.</param>
    /// <param name="paidItemsOfAffectedSubscriptions">Ítems de cobertura de las
    /// OTRAS facturas Paid restantes de las suscripciones afectadas (única
    /// cobertura válida, Doc 08 §4.1).</param>
    /// <param name="now">Momento de la evaluación: solo importan los huecos que
    /// alcanzan el presente o futuro (el pasado ya consumido no se repara).</param>
    /// <returns>Por suscripción, la lista de intervalos descubiertos (vacía = sin hueco).</returns>
    public static IReadOnlyList<CoverageGap> DetectCoverageGaps(
        Invoice voidedInvoice,
        IReadOnlyCollection<InvoiceItem> paidItemsOfAffectedSubscriptions,
        DateTimeOffset now)
    {
        var gaps = new List<CoverageGap>();

        foreach (var item in voidedInvoice.Items)
        {
            // 1. Intervalos de las OTRAS facturas válidas (Paid) de la misma
            //    suscripción que se solapen con el intervalo del ítem anulado.
            var covering = paidItemsOfAffectedSubscriptions
                .Where(i => i.SubscriptionId == item.SubscriptionId)
                .Where(i => i.CoverageStartAt < item.CoverageEndAt && item.CoverageStartAt < i.CoverageEndAt)
                .Select(i => (i.CoverageStartAt, i.CoverageEndAt))
                .OrderBy(i => i.Item1)
                .ToList();

            // 2. Restar la cobertura ajena del intervalo del ítem anulado.
            var uncovered = Subtract(item.CoverageStartAt, item.CoverageEndAt, covering);

            // 3. Solo importa el hueco que alcanza el presente o futuro: el pasado
            //    ya consumido no se repara (sin reembolsos ni ajustes, §9.4).
            gaps.AddRange(uncovered
                .Where(g => g.End > now)
                .Select(g => new CoverageGap(item.SubscriptionId, item.ModuleId, g.Start, g.End)));
        }

        return gaps;
    }

    /// <summary>
    /// Resta de intervalos clásica (Doc 08 §4.2): recorre [start, end) y devuelve
    /// los subintervalos no cubiertos por <paramref name="coveringIntervals"/>.
    /// Evaluación en semi-abierto [a, b): la contigüidad exacta no deja hueco.
    /// </summary>
    internal static IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> Subtract(
        DateTimeOffset start,
        DateTimeOffset end,
        IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> covering)
    {
        var uncovered = new List<(DateTimeOffset, DateTimeOffset)>();
        var cursor = start;

        foreach (var (coverStart, coverEnd) in covering.OrderBy(i => i.Start))
        {
            if (coverEnd <= cursor)
            {
                continue; // Cobertura íntegramente antes del cursor.
            }

            if (coverStart >= end)
            {
                break; // Cobertura después del intervalo evaluado.
            }

            if (coverStart > cursor)
            {
                uncovered.Add((cursor, coverStart));
            }

            cursor = coverEnd > cursor ? coverEnd : cursor;
            if (cursor >= end)
            {
                break;
            }
        }

        if (cursor < end)
        {
            uncovered.Add((cursor, end));
        }

        return uncovered;
    }
}
