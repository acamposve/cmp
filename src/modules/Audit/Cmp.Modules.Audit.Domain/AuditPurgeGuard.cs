namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Estado de la ventana de purga de una partición mensual (Doc 11 §6.2 regla 1):
/// la purga por DETACH PARTITION solo procede cuando (a) la verificación de la
/// cadena de la partición está en verde, (b) el checkpoint de hash está anclado
/// y (c) no existe un SecurityIncident de cadena abierto.
/// </summary>
public static class AuditPurgeGuard
{
    /// <summary>Estado del incidente de cadena usado por la guardia.</summary>
    public sealed record OpenIncident(Guid IncidentId, string Severity);

    /// <summary>
    /// Evalúa si la purga de la partición puede proceder. Devuelve el motivo de
    /// bloqueo o null si la purga está autorizada (Doc 11 §6.2 reglas 1 y 3;
    /// U12, I14, I15).
    /// </summary>
    /// <param name="chainVerifiedGreen">La verificación de la cadena de la partición está en verde.</param>
    /// <param name="checkpointAnchored">El EntryHash del último bloque está anclado en chain_checkpoints.</param>
    /// <param name="openIncident">Incidente de cadena abierto, si existe.</param>
    public static string? EvaluatePurgeBlock(
        bool chainVerifiedGreen,
        bool checkpointAnchored,
        OpenIncident? openIncident)
    {
        if (openIncident is not null)
        {
            return $"Purge blocked: open chain security incident {openIncident.IncidentId} " +
                   $"(severity {openIncident.Severity}). Resolve before purging (Doc 11 §6.2 rule 3).";
        }

        if (!chainVerifiedGreen)
        {
            return "Purge blocked: chain verification for the partition window is not green (Doc 11 §6.2 rule 1a).";
        }

        if (!checkpointAnchored)
        {
            return "Purge blocked: hash checkpoint for the last block of the partition is not anchored (Doc 11 §6.2 rule 1b).";
        }

        return null;
    }
}
