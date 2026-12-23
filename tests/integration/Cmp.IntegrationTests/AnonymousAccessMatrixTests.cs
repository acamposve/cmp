using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Cmp.IntegrationTests;

/// <summary>
/// W4-T7b (constitution §21.4, Doc 05 §4.2): matriz de acceso anónimo derivada
/// del contrato. TODA operación de cmp-api.v1.yaml que declara seguridad
/// (BearerAuth y/o M2M) responde 401 sin credenciales, y ninguna operación del
/// contrato queda sin ruta en el host (deriva contrato ↔ código). Las operaciones
/// con <c>security: []</c> son las únicas anónimas admitidas.
/// </summary>
public sealed class AnonymousAccessMatrixTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _postgres.GetConnectionString()
                    }));
            });
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    private sealed record ContractOperation(string Method, string Path, string OperationId, bool Anonymous);

    private static readonly string[] HttpMethods = ["get", "post", "put", "patch", "delete"];

    /// <summary>Las 10 operaciones anónimas aprobadas (salud, JWKS, registro, login, recuperación/restablecimiento, break-glass, aceptación de invitación).</summary>
    private static readonly string[] ApprovedAnonymousOperations =
    [
        "acceptInvitation", "breakGlassLogin", "getHealthLegacy", "getHealthLive", "getHealthReady",
        "getJwks", "login", "passwordRecovery", "passwordReset", "registerGlobalUser"
    ];

    private static List<ContractOperation> LoadOperations()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.GetFiles("CMP.slnx").Length == 0)
        {
            dir = dir.Parent;
        }

        var specPath = Path.Combine(dir!.FullName, "contracts", "openapi", "v1", "cmp-api.v1.yaml");
        var yaml = new YamlStream();
        yaml.Load(new StringReader(File.ReadAllText(specPath)));
        var root = (YamlMappingNode)yaml.Documents[0].RootNode;
        var globalSecurity = root.Children.TryGetValue("security", out var g) ? (YamlSequenceNode)g : null;

        var operations = new List<ContractOperation>();
        foreach (var (pathNode, opsNode) in (YamlMappingNode)root.Children["paths"])
        {
            foreach (var (methodNode, operationNode) in (YamlMappingNode)opsNode)
            {
                var method = ((YamlScalarNode)methodNode).Value!;
                if (!HttpMethods.Contains(method))
                {
                    continue;
                }

                var operation = (YamlMappingNode)operationNode;
                var security = operation.Children.TryGetValue("security", out var s) ? (YamlSequenceNode)s : globalSecurity;
                var anonymous = security is null
                    || security.Children.Count == 0
                    || security.Children.All(req => req is YamlMappingNode { Children.Count: 0 });
                operations.Add(new ContractOperation(
                    method.ToUpperInvariant(),
                    ((YamlScalarNode)pathNode).Value!,
                    ((YamlScalarNode)operation.Children["operationId"]).Value!,
                    anonymous));
            }
        }

        return operations;
    }

    /// <summary>Sustituye cada parámetro de ruta por un UUID (todos los ids del contrato son uuid).</summary>
    private static string Concrete(string path)
        => System.Text.RegularExpressions.Regex.Replace(path, "\\{[^}]+\\}", Guid.CreateVersion7().ToString());

    /// <summary>Normaliza una plantilla de ruta: parámetros (con o sin restricción) → {}.</summary>
    private static string Template(string path)
        => System.Text.RegularExpressions.Regex.Replace(path.TrimEnd('/'), "\\{[^}]+\\}", "{}").ToLowerInvariant();

    [Fact]
    public void ContractDeclaresExactlyTheApprovedAnonymousOperations()
    {
        var anonymous = LoadOperations().Where(o => o.Anonymous).Select(o => o.OperationId).Order().ToList();

        anonymous.ShouldBe(ApprovedAnonymousOperations.Order().ToList());
    }

    [Fact]
    public void EveryContractOperationIsMappedByTheHost()
    {
        _ = _factory!.CreateClient();
        var routes = _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => $"{method} {Template("/" + endpoint.RoutePattern.RawText!.TrimStart('/'))}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = LoadOperations()
            .Where(o => !routes.Contains($"{o.Method} {Template(o.Path)}"))
            .Select(o => $"{o.Method} {o.Path} ({o.OperationId})")
            .ToList();

        missing.ShouldBeEmpty($"operaciones del contrato sin ruta en el host:\n{string.Join('\n', missing)}");
    }

    [Fact]
    public async Task EveryProtectedOperationRejectsAnonymousCallersWith401()
    {
        var client = _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var protectedOperations = LoadOperations().Where(o => !o.Anonymous).ToList();
        protectedOperations.Count.ShouldBeGreaterThan(100);

        var failures = new List<string>();
        foreach (var operation in protectedOperations)
        {
            using var request = new HttpRequestMessage(new HttpMethod(operation.Method), Concrete(operation.Path));

            // Sin Authorization ni cookie. Sí se envía la cabecera anti-CSRF: no es
            // una credencial y aísla la verificación de autenticación (Doc 16 §3.1).
            request.Headers.Add("X-Requested-With", "CMP-SPA");
            if (operation.Method is "POST" or "PUT" or "PATCH")
            {
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                failures.Add($"{operation.Method} {operation.Path} ({operation.OperationId}) → {(int)response.StatusCode}");
            }
        }

        failures.ShouldBeEmpty(
            $"{failures.Count}/{protectedOperations.Count} operaciones protegidas no responden 401 sin token:\n"
            + string.Join('\n', failures));
    }

    [Fact]
    public async Task AnonymousCompanyRegistrationNeverReachesTheDomain()
    {
        // Defecto W4-T7: POST /companies anónimo llegaba a la validación de
        // dominio con contexto de plataforma implícito.
        var client = _factory!.CreateClient();
        var response = await client.PostAsync(
            "/api/v1/companies",
            new StringContent("""{"legalName":"x"}""", Encoding.UTF8, "application/json"));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ForgedOrExpiredBearerIsRejected()
    {
        var client = _factory!.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing-documents");
        // Token alg:none sin firma, construido en tiempo de ejecución (sin literal
        // JWT en el repositorio, que el escaneo de secretos marcaría).
        var forged = string.Concat(
            Base64Url("""{"alg":"none"}"""), ".",
            Base64Url("""{"sub":"1","role":"CMP Admin Full"}"""), ".");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", forged);

        var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string Base64Url(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
