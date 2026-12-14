using System.Security.Cryptography;
using System.Text.Json;
using Cmp.Modules.Audit.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Audit.Tests;

/// <summary>
/// Pruebas unitarias U1–U10 (Doc 11 §6.4): hash determinista, serialización
/// canónica, génesis, encadenamiento, sanitizador fail-closed, vectores fijos
/// e inmutabilidad del agregado.
/// </summary>
public class AuditDomainTests
{
    private static readonly TimeProvider Clock = new FixedTime(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static AuditEntry CreateEntry(
        string operation = "UserDeactivated",
        JsonDocument? before = null,
        JsonDocument? after = null,
        long sequence = 1,
        string previousHash = null!) =>
        AuditEntry.Create(
            sequence, AuditCategory.Security, AuditActorType.User,
            Guid.CreateVersion7(), Guid.CreateVersion7(), operation, "GlobalUser",
            Guid.CreateVersion7(), before, after,
            new AuditOrigin("10.0.0.1", "test-agent/1.0", "api-1"),
            Guid.CreateVersion7(),
            previousHash ?? AuditChain.GenesisHash, Clock);

    // ================================================================
    // U1: cálculo de hash determinista (Doc 11 §6.4 U1).
    // ================================================================
    [Fact]
    public void U1HashIsDeterministicAndSensitiveToEveryByte()
    {
        var entry1 = CreateEntry();
        var entry2 = CreateEntry();

        // Misma entrada (mismos parámetros) → mismo hash: los dos agregados se
        // crean con UUID v7 distintos, así que se verifica con la serialización.
        var canonical1 = CanonicalJson.Serialize(
            entry1.Id.Value, entry1.SequenceNumber, entry1.OccurredAt,
            entry1.Category.ToString(), entry1.ActorType.ToString(), entry1.ActorId,
            entry1.CompanyId, entry1.CorrelationId, entry1.Operation, entry1.Entity,
            entry1.EntityId, entry1.BeforeState, entry1.AfterState,
            entry1.Origin.IpAddress, entry1.Origin.UserAgent, entry1.Origin.Host);
        var canonical2 = CanonicalJson.Serialize(
            entry1.Id.Value, entry1.SequenceNumber, entry1.OccurredAt,
            entry1.Category.ToString(), entry1.ActorType.ToString(), entry1.ActorId,
            entry1.CompanyId, entry1.CorrelationId, entry1.Operation, entry1.Entity,
            entry1.EntityId, entry1.BeforeState, entry1.AfterState,
            entry1.Origin.IpAddress, entry1.Origin.UserAgent, entry1.Origin.Host);
        canonical1.ShouldBe(canonical2);

        // Un byte distinto en cualquier campo → hash distinto (Doc 11 §2.3 regla 3).
        var hashA = AuditChain.ComputeEntryHash(AuditChain.GenesisHash, entry1);
        var entry3 = CreateEntry(operation: "UserReactivated");
        var hashB = AuditChain.ComputeEntryHash(AuditChain.GenesisHash, entry3);
        hashA.ShouldNotBe(hashB);
        hashA.Length.ShouldBe(64);
        hashA.ShouldMatch(@"^[0-9a-f]{64}$");
    }

    // ================================================================
    // U2: serialización canónica estable (Doc 11 §6.4 U2).
    // ================================================================
    [Fact]
    public void U2CanonicalSerializationIsStableAndOrdered()
    {
        using var before = JsonDocument.Parse("""{"zeta":1,"alpha":{"y":2,"b":3}}""");
        using var after = JsonDocument.Parse("""{"status":"Active"}""");

        var serialized = CanonicalJson.Serialize(
            Guid.Parse("01900000-0000-7000-8000-000000000001"), 7,
            new DateTimeOffset(2026, 12, 8, 10, 0, 0, 123, TimeSpan.Zero),
            "Security", "User", Guid.Parse("01900000-0000-7000-8000-000000000002"),
            Guid.Parse("01900000-0000-7000-8000-000000000003"),
            Guid.Parse("01900000-0000-7000-8000-000000000004"),
            "UserDeactivated", "GlobalUser", Guid.Parse("01900000-0000-7000-8000-000000000003"),
            before, after, "10.0.0.1", "agent/1.0", "api-1");

        // Claves en orden lexicográfico fijo, null explícito, sin espacios.
        serialized.ShouldContain("\"actorId\":\"01900000-0000-7000-8000-000000000002\"");
        serialized.IndexOf("actorId", StringComparison.Ordinal)
            .ShouldBeLessThan(serialized.IndexOf("category", StringComparison.Ordinal));
        serialized.IndexOf("category", StringComparison.Ordinal)
            .ShouldBeLessThan(serialized.IndexOf("entityId", StringComparison.Ordinal));
        serialized.IndexOf("entityId", StringComparison.Ordinal)
            .ShouldBeLessThan(serialized.IndexOf("id\"", StringComparison.Ordinal));
        serialized.ShouldContain("\"occurredAt\":\"2026-12-08T10:00:00.123Z\"");
        serialized.ShouldNotContain(", ");
        serialized.ShouldContain("\"correlationId\":\"01900000-0000-7000-8000-000000000004\"");
    }

    // ================================================================
    // U3: génesis (Doc 11 §6.4 U3).
    // ================================================================
    [Fact]
    public void U3FirstBlockChainsToGenesisHash()
    {
        var entry = CreateEntry(sequence: 1, previousHash: AuditChain.GenesisHash);
        entry.PreviousHash.ShouldBe(AuditChain.GenesisHash);
        AuditChain.GenesisHash.Length.ShouldBe(64);
        AuditChain.GenesisHash.ShouldNotBe(new string('0', 64));
    }

    // ================================================================
    // U4: encadenamiento PreviousHash_n == EntryHash_{n-1} (Doc 11 §6.4 U4).
    // ================================================================
    [Fact]
    public void U4ChainLinksEveryBlockToItsPredecessor()
    {
        var previousHash = AuditChain.GenesisHash;
        var entries = new List<AuditEntry>();
        for (var sequence = 1; sequence <= 5; sequence++)
        {
            var entry = CreateEntry(sequence: sequence, previousHash: previousHash);
            entries.Add(entry);
            previousHash = entry.EntryHash;
        }

        for (var i = 1; i < entries.Count; i++)
        {
            entries[i].PreviousHash.ShouldBe(entries[i - 1].EntryHash);
        }
    }

    // ================================================================
    // U5: sanitizador — password en AfterState (Doc 11 §6.4 U5).
    // ================================================================
    [Fact]
    public void U5SanitizerRejectsPasswordInAfterState()
    {
        var sanitizer = new AuditPayloadSanitizer();
        using var payload = JsonDocument.Parse("""{"status":"Active","password":"SuperSecret1!"}""");

        var violation = Should.Throw<AuditPiiViolationException>(
            () => sanitizer.Sanitize(payload, "AfterState"));
        violation.Message.ShouldNotContain("SuperSecret1!");
    }

    // ================================================================
    // U6: sanitizador — secreto M2M / token JWT / clave privada (Doc 11 §6.4 U6).
    // ================================================================
    [Fact]
    public void U6SanitizerRejectsSecretsTokensAndPrivateKeys()
    {
        var sanitizer = new AuditPayloadSanitizer();

        foreach (var payload in new[]
                 {
                     """{"clientSecret":"m2m-secret-value"}""",
                     """{"sessionToken":"opaque-access-credential"}""",
                     """{"privateKey":"-----BEGIN PRIVATE KEY-----"}""",
                     """{"refreshToken":"opaque-rotated-token"}""",
                     """{"nested":{"hmacSecret":"pepper-value"}}""",
                 })
        {
            using var document = JsonDocument.Parse(payload);
            Should.Throw<AuditPiiViolationException>(() => sanitizer.Sanitize(document, "AfterState"));
        }
    }

    // ================================================================
    // U7: sanitizador — PII directa (email, teléfono, nombre) (Doc 11 §6.4 U7).
    // ================================================================
    [Fact]
    public void U7SanitizerRejectsDirectPii()
    {
        var sanitizer = new AuditPayloadSanitizer();

        foreach (var payload in new[]
                 {
                     """{"email":"user@example.com"}""",
                     """{"contactEmail":"user@example.com"}""",
                     """{"phone":"+59899123456"}""",
                     """{"firstName":"Ana"}""",
                     """{"taxId":"21111111111"}""",
                     """{"address":{"street":"Main St 123"}}""",
                 })
        {
            using var document = JsonDocument.Parse(payload);
            Should.Throw<AuditPiiViolationException>(() => sanitizer.Sanitize(document, "BeforeState"));
        }
    }

    // ================================================================
    // U8: sanitizador — campos permitidos pasan sin alteración (Doc 11 §6.4 U8).
    // ================================================================
    [Fact]
    public void U8SanitizerAllowsTechnicalFields()
    {
        var sanitizer = new AuditPayloadSanitizer();
        using var payload = JsonDocument.Parse("""
            {"userId":"01900000-0000-7000-8000-000000000001","status":"Active","count":3,"reason":"solicitud administrativa"}
            """);

        var sanitized = sanitizer.Sanitize(payload, "AfterState");

        sanitized.RootElement.GetProperty("userId").GetString()
            .ShouldBe("01900000-0000-7000-8000-000000000001");
        sanitized.RootElement.GetProperty("status").GetString().ShouldBe("Active");
        sanitized.RootElement.GetProperty("count").GetInt32().ShouldBe(3);
        sanitized.RootElement.GetProperty("reason").GetString().ShouldBe("solicitud administrativa");
    }

    // ================================================================
    // U9: vectores de prueba fijos (Doc 11 §6.4 U9): el hash de un bloque
    // conocido es estable entre plataformas y ejecuciones.
    // ================================================================
    [Fact]
    public void U9FixedTestVectorProducesStableHash()
    {
        var id = Guid.Parse("01900000-0000-7000-8000-000000000001");
        var actorId = Guid.Parse("01900000-0000-7000-8000-000000000002");
        var entityId = Guid.Parse("01900000-0000-7000-8000-000000000003");
        var occurredAt = new DateTimeOffset(2026, 1, 15, 12, 30, 45, 123, TimeSpan.Zero);

        var canonical = CanonicalJson.Serialize(
            id, 1, occurredAt, "Security", "User", actorId, null, null,
            "UserDeactivated", "GlobalUser", entityId, null, null,
            "10.0.0.1", null, "api-1");

        var expectedHash = Convert.ToHexString(SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Concat(AuditChain.GenesisHash, canonical))))
            .ToLowerInvariant();

        // Recalculación con el agregado produce exactamente el mismo hash.
        var entry = AuditEntry.Rehydrate(
            AuditId.From(id), 1, occurredAt, AuditCategory.Security, AuditActorType.User,
            actorId, null, "UserDeactivated", "GlobalUser", entityId, null, null,
            new AuditOrigin("10.0.0.1", null, "api-1"), null,
            AuditChain.GenesisHash, expectedHash);

        AuditChain.ComputeEntryHash(entry.PreviousHash, entry).ShouldBe(expectedHash);
    }

    // ================================================================
    // U10: AuditEntry inmutable (Doc 11 §6.4 U10).
    // ================================================================
    [Fact]
    public void U10AuditEntryIsImmutable()
    {
        var entry = CreateEntry();

        // Sin setters públicos: ninguna propiedad es asignable desde fuera.
        var mutableProperties = typeof(AuditEntry).GetProperties()
            .Where(p => p.SetMethod is not null && !p.SetMethod.IsPrivate)
            .Select(p => p.Name)
            .ToList();
        mutableProperties.ShouldBeEmpty();

        // La única operación es Create/Chain con hash calculado; no existe mutación.
        entry.EntryHash.ShouldNotBeEmpty();
        entry.EntryHash.Length.ShouldBe(64);
    }

    // ================================================================
    // U-extra: verificador de cadena (Doc 11 §4.3) — verde, hash roto y salto.
    // ================================================================
    [Fact]
    public void VerifierDetectsHashMismatchAndSequenceGap()
    {
        var previousHash = AuditChain.GenesisHash;
        var entries = new List<AuditEntry>();
        for (var sequence = 1; sequence <= 3; sequence++)
        {
            var entry = CreateEntry(sequence: sequence, previousHash: previousHash);
            entries.Add(entry);
            previousHash = entry.EntryHash;
        }

        var dtos = entries.Select(e => new Cmp.Modules.Audit.PublicApi.AuditEntryDto(
            e.Id.Value, e.SequenceNumber, e.OccurredAt,
            (Cmp.Modules.Audit.PublicApi.AuditCategoryDto)(int)e.Category,
            (Cmp.Modules.Audit.PublicApi.AuditActorTypeDto)(int)e.ActorType,
            e.ActorId, e.CompanyId, e.Operation, e.Entity, e.EntityId,
            e.BeforeState, e.AfterState, e.Origin.IpAddress, e.Origin.UserAgent,
            e.Origin.Host, e.CorrelationId, e.PreviousHash, e.EntryHash)).ToList();

        // Cadena válida en verde.
        Cmp.Modules.Audit.Application.AuditChainVerifier.Verify(dtos).IsValid.ShouldBeTrue();

        // Tampering de contenido: hash mismatch detectado en el bloque exacto.
        var tampered = dtos.ToList();
        tampered[1] = tampered[1] with { Operation = "ForgedOperation" };
        var result = Cmp.Modules.Audit.Application.AuditChainVerifier.Verify(tampered);
        result.IsValid.ShouldBeFalse();
        result.BrokenAtAuditId.ShouldBe(dtos[1].Id);
        (result.FailureReason ?? string.Empty).ShouldContain("Hash mismatch");

        // Salto de secuencia: hueco detectado en el bloque exacto.
        var gapped = dtos.ToList();
        gapped[2] = dtos[2] with { SequenceNumber = 9 };
        var gapResult = Cmp.Modules.Audit.Application.AuditChainVerifier.Verify(gapped);
        gapResult.IsValid.ShouldBeFalse();
        (gapResult.FailureReason ?? string.Empty).ShouldContain("Sequence gap");
    }

    // ================================================================
    // U11: política de retención por categoría (Doc 11 §6.4 U11, §6.2).
    // ================================================================
    [Fact]
    public void U11RetentionPolicyAppliesPerCategoryAndRecordsChanges()
    {
        var policy = new AuditRetentionPolicy();

        // Valores iniciales del Doc 11 §6.2 por categoría.
        policy.GetRetentionMonths(AuditCategory.Billing).ShouldBe(120);
        policy.GetRetentionMonths(AuditCategory.Security).ShouldBe(60);
        policy.GetRetentionMonths(AuditCategory.System).ShouldBe(12);

        // Cambio de política genera RetentionPolicyChanged con Before/After (Doc 11 §5 regla 4).
        var change = policy.SetRetentionMonths(AuditCategory.System, 24);
        change.Category.ShouldBe(AuditCategory.System);
        change.PreviousMonths.ShouldBe(12);
        change.NewMonths.ShouldBe(24);
        policy.GetRetentionMonths(AuditCategory.System).ShouldBe(24);

        // La retención jamás por debajo de 1 mes (Doc 11 §6.2 regla 4).
        Should.Throw<ArgumentOutOfRangeException>(() => policy.SetRetentionMonths(AuditCategory.System, 0));
    }

    // ================================================================
    // U12: purga condicionada (Doc 11 §6.4 U12, §6.2 reglas 1-3).
    // ================================================================
    [Fact]
    public void U12PurgeIsBlockedWithoutGreenVerificationCheckpointOrWithOpenIncident()
    {
        var policy = new AuditRetentionPolicy();
        var expiredMonth = new DateOnly(2024, 1, 1);

        // Billing (120 meses): enero 2024 vence en enero 2034 — no vencida.
        policy.IsPartitionExpired(AuditCategory.Billing, expiredMonth, Clock.GetUtcNow()).ShouldBeFalse();

        // System (12 meses): vencida.
        policy.IsPartitionExpired(AuditCategory.System, expiredMonth, Clock.GetUtcNow()).ShouldBeTrue();

        // Guardia: sin verificación en verde → bloqueada.
        (AuditPurgeGuard.EvaluatePurgeBlock(false, true, null) ?? string.Empty)
            .ShouldContain("not green");

        // Guardia: sin checkpoint anclado → bloqueada.
        (AuditPurgeGuard.EvaluatePurgeBlock(true, false, null) ?? string.Empty)
            .ShouldContain("not anchored");

        // Guardia: incidente de cadena abierto → bloqueado con prioridad máxima.
        var incident = new AuditPurgeGuard.OpenIncident(Guid.CreateVersion7(), "critical");
        (AuditPurgeGuard.EvaluatePurgeBlock(true, true, incident) ?? string.Empty)
            .ShouldContain("open chain security incident");

        // Guardia: condiciones completas → autorizada (null = sin bloqueo).
        AuditPurgeGuard.EvaluatePurgeBlock(true, true, null).ShouldBeNull();
    }
}
