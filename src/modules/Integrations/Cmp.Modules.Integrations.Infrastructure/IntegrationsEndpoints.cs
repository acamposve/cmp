using System.Text;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Integrations (Doc 09 §6.5). La gestión de
/// credenciales es exclusiva de CMP Admin Full; la creación y rotación devuelven
/// el secreto UNA sola vez (Doc 09 §3.1). Ningún endpoint devuelve secret_hash ni
/// material derivado. Mensajes en español (constitution §23.1), RFC 9457.
/// </summary>
public static class IntegrationsEndpoints
{
    public static IEndpointRouteBuilder MapIntegrationsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/integrations").WithTags("Integrations");

        // GET /api/v1/integrations/credentials — listado de metadatos (CMP Admin Full).
        group.MapGet("/credentials", async (
            IM2mCredentialRepository repository,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor);
            if (forbidden is not null)
            {
                return forbidden;
            }

            var list = await repository.ListAsync(ct);
            return Results.Ok(list.Select(ToSummary).ToList());
        }).RequireAuthorization();

        // POST /api/v1/integrations/credentials — creación (secreto una sola vez).
        group.MapPost("/credentials", async (
            CreateM2mCredentialRequest request,
            M2mCredentialService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor);
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await service.CreateAsync(
                new CreateM2mCredentialCommand(
                    request.ProductId, request.ExpiresAt, tenantAccessor.Current.UserId ?? Guid.Empty), ct);
            if (result.IsSuccess)
            {
                return Results.Created($"/api/v1/integrations/credentials/{result.Value.Id}", result.Value);
            }

            return MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/integrations/credentials/{id}/rotate — rotación sin downtime.
        group.MapPost("/credentials/{id:guid}/rotate", async (
            Guid id,
            RotateM2mCredentialRequest request,
            M2mCredentialService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor);
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await service.RotateAsync(
                new RotateM2mCredentialCommand(id, request.GraceHours, tenantAccessor.Current.UserId ?? Guid.Empty), ct);
            if (result.IsSuccess)
            {
                return Results.Created($"/api/v1/integrations/credentials/{id}", result.Value);
            }

            return MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/integrations/credentials/{id}/revoke — revocación inmediata.
        group.MapPost("/credentials/{id:guid}/revoke", async (
            Guid id,
            RevokeM2mCredentialRequest request,
            M2mCredentialService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor);
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await service.RevokeAsync(
                new RevokeM2mCredentialCommand(id, request.Reason, tenantAccessor.Current.UserId ?? Guid.Empty), ct);
            if (result.IsSuccess)
            {
                return Results.Ok();
            }

            return MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/integrations/token — intercambio Basic por token opaco 10 min
        // (Modo 2, Doc 09 §4.2). Rate limiting y registro de intentos fallidos.
        app.MapPost("/api/v1/integrations/token", async (
            HttpRequest request,
            M2mTokenService tokenService,
            CancellationToken ct) =>
        {
            var (clientId, secret) = ParseBasicCredentials(request);
            if (clientId is null || secret is null)
            {
                return Problem401();
            }

            var issued = await tokenService.IssueTokenAsync(clientId, secret, ct);
            return issued is null
                ? Problem401()
                : Results.Ok(new { token = issued.Value.Token, expiresAtUtc = issued.Value.ExpiresAtUtc });
        }).AllowAnonymous();

        // GET /api/v1/integrations/capabilities — techo de capacidades (CMP Admin
        // Full: todas; producto satélite M2M: solo las propias, Doc 09 §6.5).
        app.MapGet("/api/v1/integrations/capabilities", async (
            IProductCapabilityApprovalRepository approvals,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (tenantAccessor.Current.IsPlatformAdmin)
            {
                var all = await approvals.ListAllAsync(ct);
                return Results.Ok(all.Select(ToApprovalResponse).ToList());
            }

            // Producto satélite M2M: solo las aprobaciones de su producto (I15).
            var productId = M2mContextFeature.CurrentProductId(tenantAccessor);
            if (productId is null)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    extensions: new Dictionary<string, object?> { ["code"] = "Integrations.Forbidden" });
            }

            var list = await approvals.ListByProductAsync(productId.Value, ct);
            return Results.Ok(list.Select(ToApprovalResponse).ToList());
        }).RequireAuthorization();

        // POST /api/v1/integrations/capabilities/verify — endpoint de demostración
        // del enforcement de capacidades (Doc 09 §4.3.1): exige la capacidad
        // cmp-portal.module-requests.create al principal M2M autenticado.
        app.MapPost("/api/v1/integrations/capabilities/verify", () => Results.Ok(new { verified = true }))
            .RequireAuthorization()
            .WithMetadata(new RequiredCapabilityAttribute("cmp-portal.module-requests.create"));

        // GET /api/v1/companies/{companyId}/sync-digest?productId=... — digest de
        // estado autoritativo (Doc 09 §5). M2M puro con capacidad aprobada; el
        // producto de la credencial debe coincidir y la empresa estar en alcance.
        app.MapGet("/api/v1/companies/{companyId:guid}/sync-digest", async (
            Guid companyId,
            Guid? productId,
            HttpContext httpContext,
            SyncDigestService digestService,
            CancellationToken ct) =>
        {
            var principal = M2mContextFeature.CurrentPrincipal;
            if (principal is null)
            {
                return Results.Problem(statusCode: 401, title: "unauthorized",
                    extensions: new Dictionary<string, object?> { ["code"] = "m2m_required" });
            }

            if (productId is null || productId == Guid.Empty)
            {
                return Results.Problem(statusCode: 400, title: "bad_request",
                    extensions: new Dictionary<string, object?> { ["code"] = "integrations.product_required" });
            }

            // Una credencial solo consulta el digest de su propio producto (I15).
            if (principal.ProductId != productId.Value)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    extensions: new Dictionary<string, object?> { ["code"] = "integrations.product_mismatch" });
            }

            var result = await digestService.GetAsync(companyId, productId.Value, ct);
            if (result is null)
            {
                // 404 anti-enumeración: empresa fuera del alcance del producto.
                return Results.Problem(statusCode: 404, title: "not_found",
                    extensions: new Dictionary<string, object?> { ["code"] = "integrations.company_not_in_scope" });
            }

            var etag = $"W/\"{result.Digest}\"";
            httpContext.Response.Headers.ETag = etag;
            if (MatchesIfNoneMatch(httpContext.Request.Headers.IfNoneMatch.ToString(), result.Digest))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            return Results.Ok(new
            {
                companyId = result.CompanyId,
                productId = result.ProductId,
                digest = result.Digest,
                stateEpoch = result.StateEpoch,
                computedAt = result.ComputedAtUtc,
                schemaVersion = result.SchemaVersion,
            });
        })
            .RequireAuthorization("M2m")
            .WithTags("Integrations")
            .WithMetadata(new RequiredCapabilityAttribute("integrations.sync-digest.read"));

        return app;
    }

    /// <summary>
    /// Compara If-None-Match con el digest del ETag débil. Acepta W/"hash",
    /// "hash", hash desnudo, múltiples valores y "*" (Doc 09 §5.2, I19).
    /// </summary>
    private static bool MatchesIfNoneMatch(string? header, string digest)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        foreach (var raw in header.Split(','))
        {
            var value = raw.Trim();
            if (value == "*")
            {
                return true;
            }

            if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            {
                value = value[2..];
            }

            value = value.Trim().Trim('"');
            if (string.Equals(value, digest, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static object ToSummary(M2mCredential credential) => new
    {
        id = credential.Id.Value,
        productId = credential.ProductId,
        clientId = credential.ClientId,
        status = credential.Status.ToString(),
        expiresAt = credential.ExpiresAt,
        graceRotationEndsAt = credential.GraceRotationEndsAt,
        approvedCapabilities = credential.ApprovedCapabilities,
    };

    private static object ToApprovalResponse(ProductCapabilityApproval approval) => new
    {
        id = approval.Id.Value,
        productId = approval.ProductId,
        capabilityKey = approval.CapabilityKey,
        approvedByUserId = approval.ApprovedByUserId,
        approvedAt = approval.ApprovedAt,
        revokedAt = approval.RevokedAt,
        active = approval.IsActive(DateTimeOffset.UtcNow),
    };

    private static IResult Problem401() => Results.Problem(statusCode: 401, title: "unauthorized",
        extensions: new Dictionary<string, object?> { ["code"] = "Integrations.InvalidCredentials" });

    private static IResult MapError(Error error) => error.Type switch
    {
        ErrorType.Validation => Results.Problem(
            title: "Validación fallida", statusCode: 400, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.NotFound => Results.Problem(
            title: "No encontrado", statusCode: 404, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Conflict => Results.Problem(
            title: "Conflicto", statusCode: 409, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Forbidden => Results.Problem(
            title: "Prohibido", statusCode: 403, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        _ => Results.Problem(
            title: "Error interno", statusCode: 500, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            })
    };

    private static IResult? EnsurePlatformAdmin(ITenantContextAccessor tenantAccessor) =>
        tenantAccessor.Current.IsPlatformAdmin
            ? null
            : Results.Problem(statusCode: 403, title: "forbidden",
                detail: "La gestión de credenciales M2M es exclusiva de CMP Admin Full (Doc 09 §6.5).");

    private static (string? ClientId, string? Secret) ParseBasicCredentials(HttpRequest request)
    {
        var header = request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        try
        {
            var decoded = Convert.FromBase64String(header["Basic ".Length..]);
            var parts = Encoding.UTF8.GetString(decoded).Split(':', 2);
            return parts.Length == 2 ? (parts[0], parts[1]) : (null, null);
        }
        catch (FormatException)
        {
            return (null, null);
        }
    }
}

/// <summary>Request de creación de credencial M2M (Doc 09 §6.5).</summary>
public sealed record CreateM2mCredentialRequest(Guid ProductId, DateTimeOffset? ExpiresAt);

/// <summary>Request de rotación con ventana de gracia opcional (Doc 09 §3.3).</summary>
public sealed record RotateM2mCredentialRequest(int? GraceHours);

/// <summary>Request de revocación con motivo obligatorio (Doc 09 §3.3 regla 3).</summary>
public sealed record RevokeM2mCredentialRequest(string Reason);
