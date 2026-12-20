using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Amazon.S3;
using Cmp.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Shouldly;
using Testcontainers.Minio;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de las sondas de salud (Doc 15 §2.3): liveness sin dependencias,
/// readiness con PostgreSQL, Object Storage y Secret Manager reales, sin
/// autenticación y sin exponer detalles de infraestructura.
/// </summary>
public sealed class HealthEndpointsIntegrationTests : IAsyncLifetime
{
    private const string BucketName = "cmp-health-test";
    private const string MissingBucketName = "cmp-health-missing-bucket";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private readonly MinioContainer _minio = new MinioBuilder()
        .WithImage("elestio/minio:latest")
        .WithUsername("minioadmin")
        .WithPassword("minioadmin")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await _minio.StartAsync();

        _factory = CreateFactory(BucketName);
        _client = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var s3 = scope.ServiceProvider.GetRequiredService<IAmazonS3>();
        await s3.PutBucketAsync(BucketName);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _minio.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task LiveAndLegacyHealthAreAnonymousAndHealthy()
    {
        _client.DefaultRequestHeaders.Authorization = null;

        foreach (var path in new[] { "/health/live", "/health" })
        {
            var response = await _client.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("status").GetString().ShouldBe("Healthy");
            response.Headers.Contains("X-Correlation-Id").ShouldBeTrue();
        }
    }

    [Fact]
    public async Task ReadyIsHealthyWithoutAuthenticationAndDoesNotExposeDependencyDetails()
    {
        _client.DefaultRequestHeaders.Authorization = null;

        var response = await _client.GetAsync("/health/ready");
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, raw);

        var body = JsonSerializer.Deserialize<JsonElement>(raw);
        body.GetProperty("status").GetString().ShouldBe("Healthy");

        var lower = raw.ToLowerInvariant();
        lower.ShouldNotContain("postgres");
        lower.ShouldNotContain("minio");
        lower.ShouldNotContain("bucket");
        lower.ShouldNotContain("secret");
        lower.ShouldNotContain(BucketName);
    }

    [Fact]
    public async Task ReadyReturns503ProblemWithStableCodeWhenObjectStorageIsUnavailable()
    {
        await using var failingFactory = CreateFactory(MissingBucketName);
        using var client = failingFactory.CreateClient();

        var live = await client.GetAsync("/health/live");
        live.StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await client.GetAsync("/health/ready");
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, raw);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        var body = JsonSerializer.Deserialize<JsonElement>(raw);
        body.GetProperty("code").GetString().ShouldBe("health.unhealthy");

        var lower = raw.ToLowerInvariant();
        lower.ShouldNotContain("postgres");
        lower.ShouldNotContain("minio");
        lower.ShouldNotContain("bucket");
        lower.ShouldNotContain("secret");
        lower.ShouldNotContain(MissingBucketName);
    }

    [Fact]
    public async Task SecretManagerCheckIsUnhealthyWhenCanaryCannotBeRead()
    {
        var check = new SecretManagerReadinessHealthCheck(new ThrowingSecretVault());
        var result = await check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);
        result.Status.ShouldBe(HealthStatus.Unhealthy);
    }

    private WebApplicationFactory<Program> CreateFactory(string bucketName) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _postgres.GetConnectionString(),
                        ["Documents:Storage:ServiceUrl"] = _minio.GetConnectionString(),
                        ["Documents:Storage:AccessKey"] = "minioadmin",
                        ["Documents:Storage:SecretKey"] = "minioadmin",
                        ["Documents:Storage:BucketName"] = bucketName,
                        ["Documents:Storage:EnableServerSideEncryption"] = "false",
                    }));
            });

    private sealed class ThrowingSecretVault : Cmp.Modules.Identity.Infrastructure.ISecretVault
    {
        public Task<byte[]?> GetSecretAsync(string secretKey, CancellationToken ct = default) =>
            throw new InvalidOperationException("Secret Manager no disponible.");

        public Task SetSecretAsync(string secretKey, byte[] value, CancellationToken ct = default) =>
            throw new InvalidOperationException("Secret Manager no disponible.");

        public Task DestroySecretAsync(string secretKey, CancellationToken ct = default) =>
            throw new InvalidOperationException("Secret Manager no disponible.");
    }
}
