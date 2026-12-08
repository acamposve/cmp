using Cmp.Modules.Audit.Domain;
using Cmp.Modules.Audit.PublicApi;

namespace Cmp.Modules.Audit.Application;

/// <summary>
/// Verificador de la cadena criptográfica (Doc 11 §4.3): valida (a) consecutividad
/// estricta de sequence_number, (b) PreviousHash_n == EntryHash_{n-1} (con génesis
/// para n=1), (c) EntryHash_n == SHA-256(PreviousHash_n || CanonicalSerialize(Entry_n))
/// recalculado. Se detiene en el primer bloque inválido con su causa exacta.
/// </summary>
public static class AuditChainVerifier
{
    public static ChainVerificationResult Verify(IReadOnlyList<AuditEntryDto> entries)
    {
        if (entries.Count == 0)
        {
            return new ChainVerificationResult(true, 0, null, null);
        }

        string? previousHash = null;
        long expectedSequence = 0;

        foreach (var entry in entries)
        {
            expectedSequence++;

            // (a) Consecutividad estricta de sequence_number (Doc 11 §2.1 regla 2).
            if (entry.SequenceNumber != expectedSequence)
            {
                return new ChainVerificationResult(
                    false,
                    expectedSequence - 1,
                    entry.Id,
                    $"Sequence gap: expected {expectedSequence}, found {entry.SequenceNumber}.");
            }

            // (b) Encadenamiento: génesis para el primer bloque, EntryHash_{n-1} después.
            var expectedPrevious = expectedSequence == 1
                ? AuditChain.GenesisHash
                : previousHash;
            if (!string.Equals(entry.PreviousHash, expectedPrevious, StringComparison.Ordinal))
            {
                return new ChainVerificationResult(
                    false,
                    expectedSequence - 1,
                    entry.Id,
                    expectedSequence == 1
                        ? "Genesis mismatch: first block does not chain to GenesisHash."
                        : "Chain break: PreviousHash does not match the previous EntryHash.");
            }

            // (c) Recalculación del hash con la serialización canónica (Doc 11 §2.3).
            var recomputed = AuditChain.ComputeEntryHash(entry.PreviousHash, ToDomainShape(entry));
            if (!string.Equals(recomputed, entry.EntryHash, StringComparison.Ordinal))
            {
                return new ChainVerificationResult(
                    false,
                    expectedSequence - 1,
                    entry.Id,
                    "Hash mismatch: EntryHash does not match the canonical recomputation.");
            }

            previousHash = entry.EntryHash;
        }

        return new ChainVerificationResult(true, entries.Count, null, null);
    }

    /// <summary>Adapta el DTO a la forma que consume el calculador canónico.</summary>
    private static Domain.AuditEntry ToDomainShape(AuditEntryDto dto)
        => Domain.AuditEntry.Rehydrate(
            Domain.AuditId.From(dto.Id),
            dto.SequenceNumber,
            dto.OccurredAt,
            MapCategory(dto.Category),
            MapActorType(dto.ActorType),
            dto.ActorId,
            dto.CompanyId,
            dto.Operation,
            dto.Entity,
            dto.EntityId,
            dto.BeforeState,
            dto.AfterState,
            new AuditOrigin(dto.IpAddress, dto.UserAgent, dto.Host),
            dto.CorrelationId,
            dto.PreviousHash,
            dto.EntryHash);

    private static AuditCategory MapCategory(AuditCategoryDto category) => category switch
    {
        AuditCategoryDto.Identity => AuditCategory.Identity,
        AuditCategoryDto.Users => AuditCategory.Users,
        AuditCategoryDto.Authorization => AuditCategory.Authorization,
        AuditCategoryDto.Commercial => AuditCategory.Commercial,
        AuditCategoryDto.Billing => AuditCategory.Billing,
        AuditCategoryDto.Licenses => AuditCategory.Licenses,
        AuditCategoryDto.Security => AuditCategory.Security,
        _ => AuditCategory.System,
    };

    private static AuditActorType MapActorType(AuditActorTypeDto actorType) => actorType switch
    {
        AuditActorTypeDto.User => AuditActorType.User,
        AuditActorTypeDto.Process => AuditActorType.Process,
        _ => AuditActorType.System,
    };
}
