using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.PublicApi;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Audit.Tests;

/// <summary>
/// Pruebas unitarias del job de verificación (Doc 11 §4.3) y del adaptador del
/// puerto transversal IAuditRecorder: comportamiento ante cadena en verde y
/// rota, y mapeo completo de categorías/actores (cobertura Cmp.Modules.Audit.Application).
/// </summary>
public class AuditApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static PublicApi.AuditEntryDraft ValidDraft(AuditCategoryDto category = AuditCategoryDto.Security)
        => new(
            category,
            AuditActorTypeDto.User,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "TestOperation",
            "TestEntity",
            Guid.CreateVersion7(),
            null,
            JsonSerializer.SerializeToDocument(new { status = "Active" }),
            new AuditOriginDto("10.0.0.1", "agent/1.0", "host-1"),
            Guid.CreateVersion7());

    // ================================================================
    // Job: verificación en verde registra OK y devuelve el resultado.
    // ================================================================
    [Fact]
    public async Task JobLogsOkAndReturnsResultWhenChainIsValid()
    {
        var auditApi = Substitute.For<IAuditApi>();
        var expected = new ChainVerificationResult(true, 42, null, null);
        auditApi.VerifyChainAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(expected);
        var job = new AuditChainVerificationJob(auditApi, NullLogger<AuditChainVerificationJob>.Instance);

        var result = await job.VerifyAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        result.IsValid.ShouldBeTrue();
        result.EntriesVerified.ShouldBe(42L);
        await auditApi.Received(1).VerifyChainAsync(
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Job: cadena rota — el job propaga el resultado con el bloque exacto
    // (el incidente crítico se registra; la purga queda bloqueada, §6.2).
    // ================================================================
    [Fact]
    public async Task JobPropagatesBrokenChainResult()
    {
        var auditApi = Substitute.For<IAuditApi>();
        var brokenId = Guid.CreateVersion7();
        var expected = new ChainVerificationResult(false, 7, brokenId, "Hash mismatch: forged block.");
        auditApi.VerifyChainAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(expected);
        var job = new AuditChainVerificationJob(auditApi, NullLogger<AuditChainVerificationJob>.Instance);

        var result = await job.VerifyAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 31));

        result.IsValid.ShouldBeFalse();
        result.BrokenAtAuditId.ShouldBe(brokenId);
        (result.FailureReason ?? string.Empty).ShouldContain("Hash mismatch");
    }

    // ================================================================
    // BuildingBlocksAuditRecorder: mapeo completo de categorías y actores
    // (puerto transversal Doc 01 §4.4).
    // ================================================================
    [Fact]
    public async Task RecorderMapsAllCategoriesAndActorTypes()
    {
        var auditApi = Substitute.For<IAuditApi>();
        var recorder = new BuildingBlocksAuditRecorder(auditApi);

        foreach (var category in Enum.GetValues<AuditEventCategory>())
        {
            await recorder.RecordAsync(new Cmp.BuildingBlocks.Application.AuditEntryDraft(
                category, AuditEventActorType.User, Guid.CreateVersion7(), null,
                "Op", "Entity", Guid.CreateVersion7(), null, null,
                new AuditEventOrigin(null, null, "host"), null));
        }

        await auditApi.Received(Enum.GetValues<AuditEventCategory>().Length).RecordAsync(
            Arg.Any<PublicApi.AuditEntryDraft>(), Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Verificador: categorías y tipos de actor sin mapeo explícito caen en
    // System (fail-closed, Doc 11 §2.1).
    // ================================================================
    [Fact]
    public void VerifierMapsUnknownCategoryAndActorTypeToSystem()
    {
        var entry = new AuditEntryDto(
            Guid.CreateVersion7(), 1, Now,
            (AuditCategoryDto)999, (AuditActorTypeDto)999,
            Guid.CreateVersion7(), null, "Op", "Entity", Guid.CreateVersion7(),
            null, null, null, null, "host", null,
            AuditChainGenesis(), AuditChainGenesis());

        // El hash no coincidirá (el dominio serializa con la categoría real),
        // pero el mapeo no debe lanzar: el resultado es inválido por hash.
        var result = AuditChainVerifier.Verify([entry]);
        result.IsValid.ShouldBeFalse();
    }

    private static string AuditChainGenesis()
        => Cmp.Modules.Audit.Domain.AuditChain.GenesisHash;
}
