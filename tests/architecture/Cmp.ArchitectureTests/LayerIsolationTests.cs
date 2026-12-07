using NetArchTest.Rules;
using Xunit;

namespace Cmp.ArchitectureTests;

/// <summary>
/// Lista canónica de los 16 módulos de CMP (Doc 01 §3). Agregar un módulo exige
/// actualizar esta lista y, con ello, una decisión consciente de fronteras.
/// </summary>
public static class CmpModules
{
    public static readonly string[] Names =
    [
        "Companies", "Identity", "Authorization", "Products", "Modules",
        "Subscriptions", "BillingDocuments", "Licenses", "Integrations",
        "Events", "Audit", "Notifications", "Privacy", "Documents",
        "SecurityIncidents", "Administration"
    ];

    public const string BaseNamespace = "Cmp.Modules";
}

/// <summary>
/// Reglas de aislamiento estricto entre capas (Doc 01 §4.5, reglas 1-4):
/// Domain → solo BuildingBlocks.Domain; Application → sin Infrastructure/EF/Npgsql/AspNetCore;
/// PublicApi → sin capas internas. Puerta bloqueante de CI/CD (Doc 17 §2.1).
/// </summary>
public class LayerIsolationTests
{
    private static string FormatFailures(TestResult result) =>
        "Fronteras de arquitectura violadas: " + string.Join(", ", result.FailingTypeNames ?? []);

    [Fact]
    public void DomainShouldOnlyDependOnBuildingBlocksDomain()
    {
        foreach (var module in CmpModules.Names)
        {
            var assembly = System.Reflection.Assembly.Load($"Cmp.Modules.{module}.Domain");
            var result = Types.InAssembly(assembly)
                .That().ResideInNamespace($"Cmp.Modules.{module}.Domain")
                .ShouldNot().HaveDependencyOnAny(
                    $"Cmp.Modules.{module}.Application",
                    $"Cmp.Modules.{module}.Infrastructure",
                    $"Cmp.Modules.{module}.PublicApi",
                    "Cmp.BuildingBlocks.Application",
                    "Cmp.BuildingBlocks.Infrastructure",
                    "Cmp.BuildingBlocks.EventContracts",
                    "Microsoft.EntityFrameworkCore",
                    "Npgsql",
                    "Microsoft.AspNetCore")
                .GetResult();

            Assert.True(result.IsSuccessful, $"[{module}.Domain] {FormatFailures(result)}");
        }
    }

    [Fact]
    public void ApplicationShouldNotDependOnInfrastructureOrWeb()
    {
        foreach (var module in CmpModules.Names)
        {
            var assembly = System.Reflection.Assembly.Load($"Cmp.Modules.{module}.Application");
            var result = Types.InAssembly(assembly)
                .That().ResideInNamespace($"Cmp.Modules.{module}.Application")
                .ShouldNot().HaveDependencyOnAny(
                    $"Cmp.Modules.{module}.Infrastructure",
                    "Cmp.Modules.*.Infrastructure",
                    "Microsoft.EntityFrameworkCore",
                    "Npgsql",
                    "Microsoft.AspNetCore")
                .GetResult();

            Assert.True(result.IsSuccessful, $"[{module}.Application] {FormatFailures(result)}");
        }
    }

    [Fact]
    public void PublicApiShouldNotDependOnInternalLayers()
    {
        foreach (var module in CmpModules.Names)
        {
            var assembly = System.Reflection.Assembly.Load($"Cmp.Modules.{module}.PublicApi");
            var result = Types.InAssembly(assembly)
                .That().ResideInNamespace($"Cmp.Modules.{module}.PublicApi")
                .ShouldNot().HaveDependencyOnAny(
                    $"Cmp.Modules.{module}.Domain",
                    $"Cmp.Modules.{module}.Application",
                    $"Cmp.Modules.{module}.Infrastructure",
                    "Microsoft.EntityFrameworkCore",
                    "Npgsql",
                    "Microsoft.AspNetCore")
                .GetResult();

            Assert.True(result.IsSuccessful, $"[{module}.PublicApi] {FormatFailures(result)}");
        }
    }
}
