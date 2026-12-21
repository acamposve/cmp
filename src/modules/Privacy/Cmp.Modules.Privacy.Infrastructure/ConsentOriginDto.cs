using Cmp.Modules.Privacy.Domain;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>DTO interno de serialización del origen técnico (Doc 13 §2.1).</summary>
internal sealed record ConsentOriginDto(string? IpAddress, string? UserAgent)
{
    public ConsentOrigin ToOrigin() => new(IpAddress, UserAgent);
}
