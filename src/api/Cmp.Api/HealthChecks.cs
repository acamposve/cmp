using Amazon.S3;
using Amazon.S3.Model;
using Cmp.Modules.Documents.Infrastructure;
using Cmp.Modules.Identity.Infrastructure;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Cmp.Api;

/// <summary>
/// Sonda de preparación de PostgreSQL (Doc 15 §2.3): query trivial con timeout
/// corto. Un fallo marca la instancia como no lista sin detener el proceso.
/// </summary>
public sealed class PostgresReadinessHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = dataSource.CreateCommand("SELECT 1");
            command.CommandTimeout = 2;
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL no está disponible.", ex);
        }
    }
}

/// <summary>
/// Sonda de preparación de Object Storage (Doc 15 §2.3): comprueba acceso al
/// bucket privado configurado mediante una operación de lectura de metadatos.
/// </summary>
public sealed class ObjectStorageReadinessHealthCheck(
    IAmazonS3 s3,
    DocumentStorageOptions options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.BucketName))
        {
            return HealthCheckResult.Unhealthy("Object Storage sin bucket configurado.");
        }

        try
        {
            await s3.GetBucketLocationAsync(new GetBucketLocationRequest
            {
                BucketName = options.BucketName,
            }, cancellationToken);

            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Object Storage no está disponible.", ex);
        }
    }
}

/// <summary>
/// Sonda de preparación del Secret Manager (Doc 15 §2.3): lectura de un secreto
/// canario. La clave activa de firma JWT se crea al arrancar el host y es
/// imprescindible para emitir tokens; su lectura verifica el vault sin exponerlo.
/// </summary>
public sealed class SecretManagerReadinessHealthCheck(ISecretVault vault) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var activeKid = await vault.GetSecretAsync(JwtSigningKeyPaths.ActiveKeyId, cancellationToken);
            return activeKid is { Length: > 0 }
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Secret Manager sin secreto canario disponible.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Secret Manager no está disponible.", ex);
        }
    }
}
