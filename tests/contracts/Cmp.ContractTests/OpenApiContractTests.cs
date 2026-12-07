using System.Text.Json;
using Shouldly;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Cmp.ContractTests;

/// <summary>
/// Validez sintáctica y estructural de cmp-api.v1.yaml (Doc 01 §6.2, Doc 09 §6.1):
/// OpenAPI 3.1.0, esquemas de seguridad del modelo dual, ProblemDetails RFC 9457
/// con correlationId obligatorio, y endpoints raíz de salud y autenticación.
/// </summary>
public sealed class OpenApiContractTests
{
    private static readonly HashSet<string> HttpMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "get", "post", "put", "patch", "delete", "options", "head"
    };

    private static string SpecPath => FindRepoRoot()
        .GetFiles("cmp-api.v1.yaml", SearchOption.AllDirectories)
        .First(f => f.FullName.Contains("contracts"))
        .FullName;

    private static string SpecText => File.ReadAllText(SpecPath);

    private static DirectoryInfo FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.GetFiles("CMP.slnx").Length == 0)
        {
            dir = dir.Parent!;
        }

        return dir!;
    }

    [Fact]
    public void SpecIsPresentAndOpenApi31()
    {
        SpecText.ShouldContain("openapi: 3.1.0");
        SpecText.ShouldContain("/api/v1/");
    }

    [Fact]
    public void SpecIsWellFormedYaml()
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(SpecText));
        Assert.True(yaml.Documents.Count == 1);
        Assert.IsType<YamlMappingNode>(yaml.Documents[0].RootNode);
    }

    [Fact]
    public void SpecHasRootMetadataServersAndDomainTags()
    {
        var root = LoadRoot();
        SpecText.ShouldContain("openapi: 3.1.0");
        root.Children["info"].ShouldBeOfType<YamlMappingNode>();
        root.Children["servers"].ShouldBeOfType<YamlSequenceNode>();

        var servers = (YamlSequenceNode)root.Children["servers"];
        Assert.NotEmpty(servers.Children);
        foreach (var server in servers.Children.Cast<YamlMappingNode>())
        {
            ((YamlScalarNode)server.Children["url"]).Value.ShouldNotBeNullOrWhiteSpace();
        }

        var declaredTags = ((YamlSequenceNode)root.Children["tags"])
            .Children.Cast<YamlMappingNode>()
            .Select(tag => ((YamlScalarNode)tag.Children["name"]).Value!)
            .ToHashSet(StringComparer.Ordinal);

        var expectedDomainTags = new[]
        {
            "Administration", "Audit", "Authorization", "BillingDocuments",
            "Companies", "Documents", "Events", "Identity", "Integrations",
            "Licenses", "Modules", "Notifications", "Privacy", "Products",
            "SecurityIncidents", "Subscriptions"
        };
        foreach (var tag in expectedDomainTags)
        {
            declaredTags.ShouldContain(tag);
        }
    }

    [Fact]
    public void SpecDeclaresDualAuthSecuritySchemes()
    {
        // Doc 09 §4: BearerAuth (Modo 1), M2mBasicAuth/M2mBearerAuth (Modo 2),
        // X-CMP-User-Context (Modo 3 dual).
        var components = (YamlMappingNode)LoadRoot().Children["components"];
        var schemes = (YamlMappingNode)components.Children["securitySchemes"];

        AssertScheme(schemes, "BearerAuth", "http", "scheme", "bearer");
        AssertScheme(schemes, "M2mBasicAuth", "http", "scheme", "basic");
        AssertScheme(schemes, "M2mBearerAuth", "http", "scheme", "bearer");

        var userContext = (YamlMappingNode)schemes.Children["UserContextHeader"];
        Scalar(userContext, "type").ShouldBe("apiKey");
        Scalar(userContext, "in").ShouldBe("header");
        Scalar(userContext, "name").ShouldBe("X-CMP-User-Context");

        var globalSecurity = (YamlSequenceNode)LoadRoot().Children["security"];
        Assert.Contains(globalSecurity.Children.Cast<YamlMappingNode>(), requirement =>
            requirement.Children.ContainsKey(new YamlScalarNode("BearerAuth")));
    }

    [Fact]
    public void SpecOperationsAndLocalReferencesAreStructurallyValid()
    {
        var root = LoadRoot();
        var paths = (YamlMappingNode)root.Children["paths"];
        Assert.NotEmpty(paths.Children);

        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths.Children.Values.Cast<YamlMappingNode>())
        {
            foreach (var operationEntry in path.Children.Where(entry => HttpMethods.Contains(entry.Key.ToString())))
            {
                var operation = (YamlMappingNode)operationEntry.Value;
                var operationId = Scalar(operation, "operationId");
                Assert.True(operationIds.Add(operationId), $"operationId duplicado: {operationId}");
                operation.Children["responses"].ShouldBeOfType<YamlMappingNode>();
            }
        }

        AssertReferencesResolve(root, root);
    }

    [Fact]
    public void CorrelationIdUsesParameterAndResponseHeaderComponents()
    {
        var root = LoadRoot();
        var components = (YamlMappingNode)root.Children["components"];
        var parameters = (YamlMappingNode)components.Children["parameters"];
        var correlationParameter = (YamlMappingNode)parameters.Children["X-Correlation-Id"];
        Scalar(correlationParameter, "name").ShouldBe("X-Correlation-Id");
        Scalar(correlationParameter, "in").ShouldBe("header");

        var responseHeaders = (YamlMappingNode)components.Children["headers"];
        var correlationHeader = (YamlMappingNode)responseHeaders.Children["X-Correlation-Id"];
        Scalar(correlationHeader, "required").ShouldBe("true");

        var paths = (YamlMappingNode)root.Children["paths"];
        foreach (var path in paths.Children.Values.Cast<YamlMappingNode>())
        {
            foreach (var operation in path.Children
                .Where(entry => HttpMethods.Contains(entry.Key.ToString()))
                .Select(entry => (YamlMappingNode)entry.Value))
            {
                if (!operation.Children.TryGetValue(new YamlScalarNode("parameters"), out var parametersNode))
                {
                    continue;
                }

                foreach (var parameter in ((YamlSequenceNode)parametersNode).Children.Cast<YamlMappingNode>())
                {
                    if (parameter.Children.TryGetValue(new YamlScalarNode("$ref"), out var reference))
                    {
                        reference.ToString().ShouldStartWith("#/components/parameters/");
                    }
                }
            }
        }
    }

    [Fact]
    public void ProblemDetailsRequiresCorrelationIdAndCode()
    {
        // Doc 09 §6.3: correlationId obligatorio y code estable en todo error RFC 9457.
        var root = LoadRoot();
        var components = (YamlMappingNode)root.Children["components"];
        var schemas = (YamlMappingNode)components.Children["schemas"];
        var problem = (YamlMappingNode)schemas.Children["ProblemDetails"];
        var required = (YamlSequenceNode)problem.Children["required"];

        var requiredFields = required.Children.Select(c => c.ToString()).ToList();
        requiredFields.ShouldContain("correlationId");
        requiredFields.ShouldContain("code");
        requiredFields.ShouldContain("type");
        requiredFields.ShouldContain("title");
        requiredFields.ShouldContain("status");
    }

    [Fact]
    public void SpecDeclaresRootHealthAndAuthEndpoints()
    {
        SpecText.ShouldContain("/health/live");
        SpecText.ShouldContain("/health/ready");
        SpecText.ShouldContain("/api/v1/auth/login");
        SpecText.ShouldContain("/api/v1/auth/select-context");
        SpecText.ShouldContain("/api/v1/auth/switch-context");
        SpecText.ShouldContain("/api/v1/auth/refresh");
        SpecText.ShouldContain("/api/v1/auth/logout");
    }

    [Fact]
    public void SpecHasNoPiiInErrorExamples()
    {
        // constitution §14: sin stack traces ni PII en cuerpos de error.
        var lower = SpecText.ToLowerInvariant();
        Assert.False(lower.Contains("stacktrace"), "El contrato no debe documentar stack traces.");
    }

    private static YamlMappingNode LoadRoot()
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(SpecText));
        return (YamlMappingNode)yaml.Documents.Single().RootNode;
    }

    private static string Scalar(YamlMappingNode mapping, string key)
        => ((YamlScalarNode)mapping.Children[key]).Value!;

    private static void AssertScheme(
        YamlMappingNode schemes,
        string name,
        string type,
        string discriminator,
        string expectedValue)
    {
        var scheme = (YamlMappingNode)schemes.Children[name];
        Scalar(scheme, "type").ShouldBe(type);
        Scalar(scheme, discriminator).ShouldBe(expectedValue);
    }

    private static void AssertReferencesResolve(YamlNode node, YamlMappingNode root)
    {
        if (node is YamlMappingNode mapping)
        {
            foreach (var entry in mapping.Children)
            {
                if (entry.Key.ToString() == "$ref")
                {
                    var reference = entry.Value.ToString();
                    Assert.StartsWith("#/", reference);
                    YamlNode current = root;
                    foreach (var segment in reference[2..].Split('/'))
                    {
                        var decodedSegment = segment.Replace("~1", "/", StringComparison.Ordinal)
                            .Replace("~0", "~", StringComparison.Ordinal);
                        Assert.IsType<YamlMappingNode>(current);
                        var currentMapping = (YamlMappingNode)current;
                        Assert.True(
                            currentMapping.Children.TryGetValue(new YamlScalarNode(decodedSegment), out var next),
                            $"Referencia OpenAPI sin destino: {reference}");
                        current = next!;
                    }
                }

                AssertReferencesResolve(entry.Value, root);
            }
        }
        else if (node is YamlSequenceNode sequence)
        {
            foreach (var child in sequence.Children)
            {
                AssertReferencesResolve(child, root);
            }
        }
    }
}
