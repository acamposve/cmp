using System.Text.Json;
using Json.Schema;
using Shouldly;
using Xunit;

namespace Cmp.ContractTests;

/// <summary>
/// Validez de envelope.v1.json y los 18 esquemas de payload (Doc 10 §2.2 y §3)
/// bajo JSON Schema Draft 2020-12: aceptación con payloads válidos y rechazo con
/// campos extra (additionalProperties: false) o PII directa (Doc 10 §2.2.1).
/// </summary>
public sealed class EventSchemaContractTests
{
    private static readonly string EventsDir = FindRepoRoot()
        .GetDirectories("v1", SearchOption.AllDirectories)
        .First(d => d.FullName.Contains("contracts") && d.GetFiles("envelope.v1.json").Length > 0)
        .FullName;

    private static DirectoryInfo FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.GetFiles("CMP.slnx").Length == 0)
        {
            dir = dir.Parent!;
        }

        return dir!;
    }

    private static readonly Dictionary<string, JsonSchema> SchemaCache = new();

    private static JsonSchema LoadSchema(string fileName)
    {
        // Los esquemas llevan $id y se auto-registran: cargarlos dos veces lanza
        // "Overwriting registered schemas is not permitted". Se cachean por nombre.
        if (SchemaCache.TryGetValue(fileName, out var cached))
        {
            return cached;
        }

        var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(EventsDir, fileName)));
        SchemaCache[fileName] = schema;
        return schema;
    }

    private static EvaluationResults Evaluate(JsonSchema schema, string json)
        => schema.Evaluate(JsonElement.Parse(json), new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true
        });

    private static string FormatErrors(EvaluationResults result)
        => string.Join("; ", (result.Details ?? [])
            .Where(d => d.Errors is not null)
            .SelectMany(d => d.Errors!.Select(kvp => $"{kvp.Key}: {kvp.Value}")));

    private static readonly string[] EventTypes =
    [
        "UserDeactivated", "UserRoleChanged", "MembershipSuspended",
        "SessionRevoked", "LicenseActivated", "LicenseSuspended",
        "SubscriptionRenewed", "CompanySuspended", "CompanyReactivated",
        "CompanyDeactivated", "ProductModuleChanged",
        "InvoiceRegistered", "InvoicePaid", "InvoiceVoided",
        "CompanyDelinquencyTriggered", "CompanyDelinquencyResolved",
        "CompanyDelinquencyThresholdExceeded", "CompanyDelinquencyRegularized"
    ];

    public static IEnumerable<object[]> EventTypeNames() => EventTypes.Select(t => new object[] { t });

    [Fact]
    public void EnvelopeSchemaIsDraft202012()
    {
        // El sobre declara Draft 2020-12 (Doc 10 §2.2).
        var schemaText = File.ReadAllText(Path.Combine(EventsDir, "envelope.v1.json"));
        Assert.Contains("https://json-schema.org/draft/2020-12/schema", schemaText, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EventTypeNames))]
    public void PayloadSchemaIsDraft202012AndClosedObject(string eventType)
    {
        using var schemaDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(EventsDir, $"{eventType}.v1.json")));
        var root = schemaDocument.RootElement;

        Assert.Equal(
            "https://json-schema.org/draft/2020-12/schema",
            root.GetProperty("$schema").GetString());
        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public void EnvelopeAcceptsValidEvent()
    {
        var schema = LoadSchema("envelope.v1.json");
        const string envelope = """
            {
              "eventId": "0193f7a8-0000-7000-8000-000000000001",
              "eventType": "UserDeactivated",
              "occurredAt": "2026-12-07T12:00:00Z",
              "companyId": "0193f7a8-0000-7000-8000-000000000002",
              "productId": null,
              "schemaVersion": "1",
              "correlationId": "0193f7a8-0000-7000-8000-000000000003",
              "priority": "HighPriorityRevocation",
              "payload": {
                "userId": "0193f7a8-0000-7000-8000-000000000004",
                "deactivatedAt": "2026-12-07T12:00:00Z",
                "reason": "administrative"
              }
            }
            """;

        var result = Evaluate(schema, envelope);
        Assert.True(result.IsValid, FormatErrors(result));
    }

    [Fact]
    public void EnvelopeRejectsUnknownField()
    {
        // additionalProperties: false: un campo no declarado invalida el evento (Doc 10 §3, regla 1).
        var schema = LoadSchema("envelope.v1.json");
        const string envelope = """
            {
              "eventId": "0193f7a8-0000-7000-8000-000000000001",
              "eventType": "UserDeactivated",
              "occurredAt": "2026-12-07T12:00:00Z",
              "companyId": null,
              "productId": null,
              "schemaVersion": "1",
              "correlationId": null,
              "priority": "Normal",
              "payload": {},
              "unexpectedField": "drift"
            }
            """;

        var result = Evaluate(schema, envelope);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void EnvelopeRejectsNonUuidV7EventId()
    {
        // eventId debe ser UUID v7 (pattern del sobre, Doc 10 §2.2).
        var schema = LoadSchema("envelope.v1.json");
        const string envelope = """
            {
              "eventId": "0193f7a8-0000-1000-8000-000000000001",
              "eventType": "UserDeactivated",
              "occurredAt": "2026-12-07T12:00:00Z",
              "companyId": null,
              "productId": null,
              "schemaVersion": "1",
              "correlationId": null,
              "priority": "Normal",
              "payload": {}
            }
            """;

        var result = Evaluate(schema, envelope);
        Assert.False(result.IsValid);
    }

    [Theory]
    [MemberData(nameof(EventTypeNames))]
    public void PayloadSchemaAcceptsValidPayload(string eventType)
    {
        var schema = LoadSchema($"{eventType}.v1.json");
        var payload = JsonSerializer.Serialize(ValidPayloads[eventType]);

        var result = Evaluate(schema, payload);
        Assert.True(result.IsValid, FormatErrors(result));
    }

    [Theory]
    [MemberData(nameof(EventTypeNames))]
    public void PayloadSchemaRejectsExtraFields(string eventType)
    {
        // additionalProperties: false en todos los esquemas (fail-closed ante drift).
        var schema = LoadSchema($"{eventType}.v1.json");
        var withDrift = new Dictionary<string, object>(ValidPayloads[eventType])
        {
            ["__driftField"] = "no permitido"
        };
        var payload = JsonSerializer.Serialize(withDrift);

        var result = Evaluate(schema, payload);
        Assert.False(result.IsValid, $"{eventType} debe rechazar campos no declarados.");
    }

    [Theory]
    [MemberData(nameof(EventTypeNames))]
    public void PayloadSchemasContainNoDirectPii(string eventType)
    {
        // Doc 10 §2.2.1: cero PII directa; las personas se referencian por userId (UUID v7).
        var schemaText = File.ReadAllText(Path.Combine(EventsDir, $"{eventType}.v1.json")).ToLowerInvariant();
        foreach (var piiField in new[]
        {
            "\"name\"", "\"email\"", "\"emailaddress\"", "\"phone\"", "\"phonenumber\"",
            "\"firstname\"", "\"lastname\"", "\"address\"", "\"streetaddress\"",
            "\"dateofbirth\"", "\"birthdate\"", "\"nationalid\"", "\"ssn\""
        })
        {
            Assert.False(
                schemaText.Contains(piiField, StringComparison.Ordinal),
                $"{eventType}.v1.json contiene posible PII directa: {piiField} (Doc 10 §2.2.1).");
        }
    }

    /// <summary>Payloads válidos de aceptación por eventType (Doc 10 §3).</summary>
    private static readonly Dictionary<string, Dictionary<string, object>> ValidPayloads = new()
    {
        ["UserDeactivated"] = new()
        {
            ["userId"] = "0193f7a8-0000-7000-8000-000000000004",
            ["deactivatedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "administrative"
        },
        ["UserRoleChanged"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["userId"] = "0193f7a8-0000-7000-8000-000000000004",
            ["membershipId"] = "0193f7a8-0000-7000-8000-000000000005",
            ["changeType"] = "RoleAssigned",
            ["occurredAt"] = "2026-12-07T12:00:00Z"
        },
        ["MembershipSuspended"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["userId"] = "0193f7a8-0000-7000-8000-000000000004",
            ["membershipId"] = "0193f7a8-0000-7000-8000-000000000005",
            ["suspendedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "administrative"
        },
        ["SessionRevoked"] = new()
        {
            ["userId"] = "0193f7a8-0000-7000-8000-000000000004",
            ["sessionId"] = "0193f7a8-0000-7000-8000-000000000006",
            ["revokedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "Logout"
        },
        ["LicenseActivated"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["licenseId"] = "0193f7a8-0000-7000-8000-000000000007",
            ["subscriptionId"] = "0193f7a8-0000-7000-8000-000000000008",
            ["moduleId"] = "0193f7a8-0000-7000-8000-000000000009",
            ["coverageStartAt"] = "2026-12-07T12:00:00Z",
            ["coverageEndAt"] = "2027-12-07T12:00:00Z"
        },
        ["LicenseSuspended"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["licenseId"] = "0193f7a8-0000-7000-8000-000000000007",
            ["moduleId"] = "0193f7a8-0000-7000-8000-000000000009",
            ["suspendedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "DelinquencyGraceExpired"
        },
        ["SubscriptionRenewed"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["subscriptionId"] = "0193f7a8-0000-7000-8000-000000000008",
            ["moduleId"] = "0193f7a8-0000-7000-8000-000000000009",
            ["newCoverageStartAt"] = "2026-12-07T12:00:00Z",
            ["newCoverageEndAt"] = "2027-12-07T12:00:00Z"
        },
        ["CompanySuspended"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["suspendedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "DelinquencyThresholdExceeded",
            ["overdueUnpaidInvoices"] = 2
        },
        ["CompanyReactivated"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["reactivatedAt"] = "2026-12-07T12:00:00Z",
            ["cause"] = "DelinquencyRegularized"
        },
        ["CompanyDeactivated"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["deactivatedAt"] = "2026-12-07T12:00:00Z",
            ["reason"] = "administrative"
        },
        ["ProductModuleChanged"] = new()
        {
            ["entityType"] = "Module",
            ["productId"] = "0193f7a8-0000-7000-8000-00000000000a",
            ["moduleId"] = "0193f7a8-0000-7000-8000-000000000009",
            ["changeType"] = "CapabilitiesChanged",
            ["occurredAt"] = "2026-12-07T12:00:00Z"
        },
        ["InvoiceRegistered"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["invoiceId"] = "0193f7a8-0000-7000-8000-00000000000b",
            ["externalDocumentRef"] = "FAC-001",
            ["issuedAt"] = "2026-12-07T12:00:00Z",
            ["dueAt"] = "2027-01-07T12:00:00Z"
        },
        ["InvoicePaid"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["invoiceId"] = "0193f7a8-0000-7000-8000-00000000000b",
            ["performedBy"] = "0193f7a8-0000-7000-8000-000000000004"
        },
        ["InvoiceVoided"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["invoiceId"] = "0193f7a8-0000-7000-8000-00000000000b",
            ["reason"] = "corrección de datos",
            ["coverageGaps"] = Array.Empty<object>()
        },
        ["CompanyDelinquencyTriggered"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["status"] = "EnMora",
            ["overdueUnpaidInvoices"] = 1,
            ["pendingNotDueInvoices"] = 0,
            ["triggeredAt"] = "2026-12-07T12:00:00Z",
            ["evaluationDate"] = "2026-12-07"
        },
        ["CompanyDelinquencyResolved"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["status"] = "AlDia",
            ["overdueUnpaidInvoices"] = 0,
            ["pendingNotDueInvoices"] = 0,
            ["resolvedAt"] = "2026-12-07T12:00:00Z",
            ["evaluationDate"] = "2026-12-07"
        },
        ["CompanyDelinquencyThresholdExceeded"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["overdueUnpaidInvoices"] = 2,
            ["pendingNotDueInvoices"] = 0,
            ["exceededAt"] = "2026-12-07T12:00:00Z",
            ["evaluationDate"] = "2026-12-07"
        },
        ["CompanyDelinquencyRegularized"] = new()
        {
            ["companyId"] = "0193f7a8-0000-7000-8000-000000000002",
            ["overdueUnpaidInvoices"] = 1,
            ["pendingNotDueInvoices"] = 0,
            ["regularizedAt"] = "2026-12-07T12:00:00Z",
            ["evaluationDate"] = "2026-12-07"
        }
    };
}
