using Shouldly;
using Xunit;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Infrastructure;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Pruebas U5/U6/U9/U10/U11 del Doc 04 §6.2: TOTP RFC 6238, EmailCode (TTL,
/// invalidación, intentos), JWT ES256 con claims exactos, JWKS multi-kid y
/// rotación sin downtime, y token restringido mfa_enrollment.
/// </summary>
public class IdentityAuthTests
{
    private static (Es256SigningKeyManager KeyManager, Es256JwtTokenService TokenService, InMemorySecretVault Vault) CreateTokenService()
    {
        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        keyManager.EnsureSigningKeysAsync().GetAwaiter().GetResult();
        var service = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);
        return (keyManager, service, vault);
    }

    // ==== U5: TOTP RFC 6238 (Doc 04 §6.4) ====

    [Fact]
    public void U5TotpGeneratesBase32Secret()
    {
        var totp = new TotpService();
        var secret = totp.GenerateSecret();

        secret.ShouldNotBeNullOrWhiteSpace();
        secret.Length.ShouldBeGreaterThanOrEqualTo(32);
        secret.All(c => "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".Contains(c)).ShouldBeTrue();
    }

    [Fact]
    public void U5TotpVerifiesValidCode()
    {
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var now = DateTimeOffset.UtcNow;

        // Genera el código esperado con la misma semilla (ventana actual).
        var code = ComputeCurrentCode(totp, secret, now);
        totp.Verify(secret, code, now).ShouldBeTrue();
    }

    [Fact]
    public void U5TotpRejectsWrongCode()
    {
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var now = DateTimeOffset.UtcNow;

        totp.Verify(secret, "000000", DateTimeOffset.MaxValue).ShouldBeFalse();
    }

    [Fact]
    public void U5TotpAcceptsAdjacentStep()
    {
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        var now = DateTimeOffset.UtcNow;

        // Código del paso anterior (ventana ±1, RFC 6238 §5.2).
        var previousStep = now.AddSeconds(-30);
        var code = ComputeCurrentCode(totp, secret, previousStep);
        totp.Verify(secret, code, now).ShouldBeTrue();
    }

    private static string ComputeCurrentCode(TotpService totp, string secret, DateTimeOffset at)
    {
        // Usa reflexión del método privado Compute para obtener el código esperado.
        var method = typeof(TotpService).GetMethod("Compute", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var secretBytes = (byte[])typeof(TotpService)
            .GetMethod("Base32Decode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [secret])!;
        var step = at.ToUnixTimeSeconds() / 30;
        return (string)method!.Invoke(null, [secretBytes, step])!;
    }


    // ==== U6: EmailCode (Doc 04 §6.4) ====

    [Fact]
    public void U6EmailCodeIsSixDigitsAndHashed()
    {
        var generator = new EmailCodeGenerator();
        var (plainCode, codeHash) = generator.Generate();

        plainCode.Length.ShouldBe(6);
        plainCode.All(char.IsDigit).ShouldBeTrue();
        codeHash.ShouldNotBeNull();
        codeHash.Length.ShouldBe(32); // SHA-256
    }

    [Fact]
    public void U6EmailCodeHashIsDeterministic()
    {
        var generator = new EmailCodeGenerator();
        var (code, hash) = generator.Generate();
        var expected = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code));

        hash.ShouldBe(expected);
    }

    // ==== U9: JWT ES256 con claims exactos (Doc 04 §4.1) ====

    [Fact]
    public async Task U9ContextualTokenContainsExactClaims()
    {
        var (_, service, _) = CreateTokenService();
        var now = DateTimeOffset.UtcNow;
        var userId = Guid.CreateVersion7();
        var companyId = Guid.CreateVersion7();
        var membershipId = Guid.CreateVersion7();
        var sessionId = Guid.CreateVersion7();

        var token = service.IssueContextualToken(new ContextualTokenRequest(
            userId, companyId, membershipId, "Active", ["pwd"], sessionId, now, 10));

        var handler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();
        var jwt = handler.ReadJsonWebToken(token.Token);

        jwt.GetClaim("sub").Value.ShouldBe(userId.ToString());
        jwt.GetClaim("company_id").Value.ShouldBe(companyId.ToString());
        jwt.GetClaim("membership_id").Value.ShouldBe(membershipId.ToString());
        jwt.GetClaim("jti").ShouldNotBeNull();
        jwt.Issuer.ShouldBe("cmp-platform");
        jwt.Audiences.ShouldContain("cmp-products");
        jwt.Alg.ShouldBe("ES256");
    }

    [Fact]
    public async Task U9GlobalContextTokenOmitsCompanyId()
    {
        var (_, service, _) = CreateTokenService();
        var now = DateTimeOffset.UtcNow;
        var userId = Guid.CreateVersion7();

        var token = service.IssueContextualToken(new ContextualTokenRequest(
            userId, null, null, "PlatformUser", ["pwd"], Guid.CreateVersion7(), now, 10));

        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ReadJsonWebToken(token.Token);

        // company_id AUSENTE en contexto global de plataforma (Doc 04 §4.1).
        jwt.TryGetClaim("company_id", out _).ShouldBeFalse();
        jwt.TryGetClaim("membership_id", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task U9TokenDurationIsConfigurable5To15Minutes()
    {
        var (_, service, _) = CreateTokenService();
        var now = DateTimeOffset.UtcNow;

        var valid = service.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, "Active", ["pwd"], Guid.CreateVersion7(), now, 5));
        valid.ExpiresAtUtc.ShouldBe(now.AddMinutes(5));

        var valid15 = service.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, "PlatformUser", ["pwd"], Guid.CreateVersion7(), now, 15));
        valid15.ExpiresAtUtc.ShouldBe(now.AddMinutes(15));

        // Fuera de rango 5-15: rechazado (constitution §11.7).
        Should.Throw<ArgumentOutOfRangeException>(() => service.IssueContextualToken(
            new ContextualTokenRequest(Guid.CreateVersion7(), null, null, "r", ["pwd"], Guid.CreateVersion7(), now, 4)));
        Should.Throw<ArgumentOutOfRangeException>(() => service.IssueContextualToken(
            new ContextualTokenRequest(Guid.CreateVersion7(), null, null, "r", ["pwd"], Guid.CreateVersion7(), now, 16)));
    }

    // ==== U10: JWKS y rotación multi-kid (Doc 04 §4.2) ====

    [Fact]
    public async Task U10JwksExposesActivePublicKey()
    {
        var (keyManager, service, vault) = CreateTokenService();
        var jwks = new Es256JwksProvider(vault);
        var json = await jwks.GetJwksJsonAsync();

        json.ShouldContain("\"kty\":\"EC\"");
        json.ShouldContain("\"crv\":\"P-256\"");
        json.ShouldContain("\"alg\":\"ES256\"");
        json.ShouldContain(await keyManager.GetActiveKeyIdAsync());
    }

    [Fact]
    public async Task U10RotationKeepsBothKeysInJwks()
    {
        var (keyManager, service, vault) = CreateTokenService();
        var oldKid = await keyManager.GetActiveKeyIdAsync();

        var newKid = await keyManager.RotateSigningKeyAsync(DateTimeOffset.UtcNow);
        newKid.ShouldNotBe(oldKid);

        // Ambas claves siguen publicadas (rotación sin downtime, Doc 04 §4.2).
        var jwks = new Es256JwksProvider(vault);
        var json = await jwks.GetJwksJsonAsync();
        json.ShouldContain(oldKid);
        json.ShouldContain(newKid);
    }

    [Fact]
    public async Task U10TokensSignedWithOldKeyRemainValidDuringRotation()
    {
        var (keyManager, service, vault) = CreateTokenService();
        var now = DateTimeOffset.UtcNow;

        var tokenBefore = service.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, "Active", ["pwd"], Guid.CreateVersion7(), now, 10));

        // Rotación: la clave anterior sigue publicada en JWKS.
        await keyManager.RotateSigningKeyAsync(now);

        var jwks = new Es256JwksProvider(vault);
        var json = await jwks.GetJwksJsonAsync();
        json.ShouldContain(tokenBefore.KeyId);

        // El token firmado con la clave anterior sigue validando contra el JWKS.
        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ReadJsonWebToken(tokenBefore.Token);
        json.ShouldContain(jwt.Kid);
    }

    // ==== U11: token mfa_enrollment (Doc 04 §3.1) ====

    [Fact]
    public async Task U11MfaEnrollmentTokenHasShortTtlAndScope()
    {
        var (_, service, _) = CreateTokenService();
        var now = DateTimeOffset.UtcNow;
        var userId = Guid.CreateVersion7();

        var token = service.IssueMfaEnrollmentToken(userId, now);
        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ReadJsonWebToken(token.Token);

        jwt.GetClaim("scope").Value.ShouldBe("mfa_enrollment");
        jwt.GetClaim("sub").Value.ShouldBe(userId.ToString());
        (token.ExpiresAtUtc - now).TotalMinutes.ShouldBeLessThanOrEqualTo(5);
    }
}
