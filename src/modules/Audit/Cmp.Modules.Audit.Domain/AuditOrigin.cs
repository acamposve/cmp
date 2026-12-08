namespace Cmp.Modules.Audit.Domain;

/// <summary>Origen técnico de la operación (Doc 11 §2.1): IP, User-Agent truncado y
/// host emisor. Sin cookies ni identificadores de seguimiento (constitution §14).</summary>
public sealed record AuditOrigin(string? IpAddress, string? UserAgent, string Host);
