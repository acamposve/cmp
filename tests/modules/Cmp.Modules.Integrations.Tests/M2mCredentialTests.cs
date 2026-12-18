using System.Security.Cryptography;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>
/// Hasher determinista para pruebas: HMAC-SHA256 con pepper fijo (U3/U4). El
/// secreto en claro nunca se persiste; solo se usa en memoria durante la prueba.
/// </summary>
public sealed class FixedPepperSecretHasher : IM2mSecretHasher
{
    private static readonly byte[] Pepper = new byte[32];

    public byte[] Hash(string secret) =>
        new System.Security.Cryptography.HMACSHA256(Pepper)
            .ComputeHash(System.Text.Encoding.UTF8.GetBytes(secret));

    public string GenerateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

/// <summary>
/// Pruebas del agregado M2mCredential (Doc 09 §2–3, matriz U1–U9): generación de
/// secreto, verificación HMAC con pepper en tiempo constante, rotación sin
/// downtime con coexistencia de dos secretos, revocación inmediata y expiración.
/// </summary>
public sealed class M2mCredentialTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private const string CapabilityKey = "cmp-portal.module-requests.create";

    private static M2mCredential NewCredential(string secret, IM2mSecretHasher? hasher = null) =>
        M2mCredential.Create(
            ProductId,
            "cmp-client-1",
            (hasher ?? new FixedPepperSecretHasher()).Hash(secret),
            ["cmp-portal.module-requests.create"],
            null,
            Now);

    // U1: generación de secreto — 256 bits CSPRNG, Base64Url, nunca persistido en claro.
    [Fact]
    public void U1SecretGenerationIs256BitsBase64Url()
    {
        var hasher = new FixedPepperSecretHasher();
        var secret = hasher.GenerateSecret();

        secret.ShouldNotBeNullOrWhiteSpace();
        secret.ShouldNotContain("+");
        secret.ShouldNotContain('/');
        secret.ShouldNotContain('=');
        // 32 bytes → 43 caracteres Base64Url sin padding.
        secret.Length.ShouldBe(43);
    }

    // U2: visualización única — el agregado jamás expone el secreto en claro.
    [Fact]
    public void U2SecretIsNeverPersistedInClear()
    {
        var credential = NewCredential("secreto-en-claro-abc123");

        credential.SecretHash.Length.ShouldBe(32);
        credential.SecretHash.ShouldNotContain(b => b == default);
        // Ninguna propiedad del agregado expone el secreto en claro.
        typeof(M2mCredential).GetProperties()
            .Select(p => p.GetValue(credential)?.ToString() ?? string.Empty)
            .ShouldNotContain(s => s.Contains("secreto-en-claro"));
    }

    // U3: verificación HMAC-SHA256 con pepper — hash estable con el mismo pepper.
    [Fact]
    public void U3HmacVerificationMatchesWithSamePepper()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = NewCredential("secreto-valido", hasher);

        credential.MatchesSecret(hasher.Hash("secreto-valido"), Now).ShouldBeTrue();
        credential.MatchesSecret(hasher.Hash("secreto-valido"), Now).ShouldBeTrue();
    }

    // U4: pepper distinto no verifica (neutraliza exfiltración de la tabla).
    [Fact]
    public void U4DifferentPepperDoesNotVerify()
    {
        var credential = NewCredential("secreto-valido", new FixedPepperSecretHasher());
        var otherPepperHasher = new OtherPepperHasher();

        credential.MatchesSecret(otherPepperHasher.Hash("secreto-valido"), Now).ShouldBeFalse();
    }

    // U5: rotación abre ventana de gracia — mismo ClientId, ambos secretos autentican.
    [Fact]
    public void U5RotationKeepsBothSecretsActiveDuringGrace()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = NewCredential("secreto-antiguo", hasher);
        var oldHash = credential.SecretHash;

        credential.StartRotation(hasher.Hash("secreto-nuevo"), Now.AddHours(72), Now);

        credential.ClientId.ShouldBe("cmp-client-1");
        credential.GraceRotationEndsAt.ShouldBe(Now.AddHours(72));
        credential.RotatedSecretHash.ShouldBe(oldHash);
        credential.MatchesSecret(hasher.Hash("secreto-nuevo"), Now).ShouldBeTrue();
        credential.MatchesSecret(hasher.Hash("secreto-antiguo"), Now).ShouldBeTrue();
    }

    // U6: vencimiento de gracia — el sweeper purga el secreto anterior.
    [Fact]
    public void U6SweeperPurgesOldSecretAfterGraceExpires()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = NewCredential("secreto-antiguo", hasher);
        credential.StartRotation(hasher.Hash("secreto-nuevo"), Now.AddHours(72), Now);

        credential.CompleteRotation(Now.AddHours(72).AddSeconds(1)).ShouldBeTrue();
        credential.RotatedSecretHash.ShouldBeNull();
        credential.GraceRotationEndsAt.ShouldBeNull();
        credential.MatchesSecret(hasher.Hash("secreto-antiguo"), Now.AddHours(73)).ShouldBeFalse();
        credential.MatchesSecret(hasher.Hash("secreto-nuevo"), Now.AddHours(72)).ShouldBeTrue();
    }

    // U7: Revoke durante la gracia — revocación inmediata de ambos secretos.
    [Fact]
    public void U7RevokeDuringGraceInvalidatesBothSecretsImmediately()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = NewCredential("secreto-antiguo", hasher);
        credential.StartRotation(hasher.Hash("secreto-nuevo"), Now.AddHours(72), Now);

        credential.Revoke("compromiso sospechado", Now.AddMinutes(5));

        credential.Status.ShouldBe(M2mCredentialStatus.Revoked);
        credential.RotatedSecretHash.ShouldBeNull();
        credential.GraceRotationEndsAt.ShouldBeNull();
        credential.MatchesSecret(hasher.Hash("secreto-nuevo"), Now.AddMinutes(6)).ShouldBeFalse();
        credential.MatchesSecret(hasher.Hash("secreto-antiguo"), Now.AddMinutes(5)).ShouldBeFalse();
    }

    // U8: HasCapability con capacidad no aprobada → false.
    [Fact]
    public void U8HasCapabilityDeniesUnapprovedCapability()
    {
        var credential = NewCredential("secreto-1");

        credential.HasCapability("cmp-portal.module-requests.create").ShouldBeTrue();
        credential.HasCapability("cmp-portal.module-requests.delete").ShouldBeFalse();
        credential.HasCapability("").ShouldBeFalse();
    }

    // U9: capacidad revocada — el reemplazo del techo la elimina del alcance.
    [Fact]
    public void U9RevokedCapabilityIsRemovedFromScope()
    {
        var credential = NewCredential("secreto-1");
        credential.HasCapability("cmp-portal.module-requests.create").ShouldBeTrue();

        credential.ReplaceApprovedCapabilities([]);

        credential.HasCapability("cmp-portal.module-requests.create").ShouldBeFalse();
    }

    // U10: credencial Expired — IsUsable false.
    [Fact]
    public void U10ExpiredCredentialIsNotUsable()
    {
        var credential = M2mCredential.Create(
            ProductId, "cmp-client-2", new FixedPepperSecretHasher().Hash("s"),
            [], Now.AddHours(1), Now);

        credential.IsUsable(Now).ShouldBeTrue();
        credential.Expire(Now.AddHours(1).AddSeconds(1)).ShouldBeTrue();
        credential.Status.ShouldBe(M2mCredentialStatus.Expired);
        credential.IsUsable(Now.AddHours(2)).ShouldBeFalse();
    }

    // U-extra: re-rotar dentro de la ventana reinicia la gracia y purga el secreto
    // anterior (regla 4): tras s1→s2→s3 quedan vivos s3 (activo) y s2 (en gracia).
    [Fact]
    public void ReRotationWithinGracePurgesPreviousSecret()
    {
        var hasher = new FixedPepperSecretHasher();
        var credential = NewCredential("secreto-1", hasher);

        credential.StartRotation(hasher.Hash("secreto-2"), Now.AddHours(72), Now);
        credential.StartRotation(hasher.Hash("secreto-3"), Now.AddHours(48), Now.AddMinutes(5));

        credential.MatchesSecret(hasher.Hash("secreto-1"), Now.AddMinutes(6)).ShouldBeFalse();
        credential.MatchesSecret(hasher.Hash("secreto-2"), Now.AddMinutes(6)).ShouldBeTrue();
        credential.MatchesSecret(hasher.Hash("secreto-3"), Now.AddMinutes(5)).ShouldBeTrue();
        credential.GraceRotationEndsAt.ShouldBe(Now.AddHours(48));
    }

    // U-extra: rotación de credencial Revoked/Expired rechazada (Doc 09 §2.3).
    [Fact]
    public void RevokedCredentialCannotRotate()
    {
        var credential = NewCredential("secreto-1");
        credential.Revoke("baja del producto", Now);

        Should.Throw<InvalidOperationException>(
            () => credential.StartRotation(new byte[32], Now.AddHours(1), Now));
    }

    private sealed class OtherPepperHasher : IM2mSecretHasher
    {
        private static readonly byte[] Pepper = new byte[32];
        static OtherPepperHasher() => Pepper[0] = 0xFF;

        public byte[] Hash(string secret) =>
            new System.Security.Cryptography.HMACSHA256(Pepper)
                .ComputeHash(System.Text.Encoding.UTF8.GetBytes(secret));

        public string GenerateSecret() => "otro-secreto";
    }
}

/// <summary>
/// Pruebas de ProductCapabilityApproval (Doc 09 §2.2, U9): techo de capacidades
/// por producto con revocación efectiva en la siguiente evaluación.
/// </summary>
public sealed class ProductCapabilityApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ApprovalIsActiveUntilRevoked()
    {
        var approval = ProductCapabilityApproval.Create(
            Guid.CreateVersion7(), "cmp-portal.module-requests", Guid.CreateVersion7(), Now);

        approval.IsActive(Now).ShouldBeTrue();

        approval.Revoke(Now.AddHours(1));

        approval.IsActive(Now.AddHours(2)).ShouldBeFalse();
    }

    [Fact]
    public void RevocationIsIrreversible()
    {
        var approval = ProductCapabilityApproval.Create(
            Guid.CreateVersion7(), "cmp-portal.module-requests", Guid.CreateVersion7(), Now);

        approval.Revoke(Now.AddHours(1));

        Should.Throw<InvalidOperationException>(() => approval.Revoke(Now.AddHours(2)));
    }
}
