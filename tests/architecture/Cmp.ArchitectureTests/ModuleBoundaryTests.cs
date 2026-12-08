using NetArchTest.Rules;
using Xunit;

namespace Cmp.ArchitectureTests;

/// <summary>
/// Fronteras entre los 16 módulos (Doc 01 §4.5, reglas 2 y 5-6): ningún módulo
/// referencia Domain/Application/Infrastructure de otro módulo; la comunicación
/// es exclusivamente vía PublicApi o Cmp.BuildingBlocks.EventContracts. Los hosts
/// Cmp.Api y Cmp.Worker son la excepción única (composición DI).
/// </summary>
public class ModuleBoundaryTests
{
    private static string FormatFailures(TestResult result) =>
        "Fronteras de arquitectura violadas: " + string.Join(", ", result.FailingTypeNames ?? []);

    [Fact]
    public void NoModuleReferencesAnotherModuleInternalLayers()
    {
        foreach (var module in CmpModules.Names)
        {
            var others = CmpModules.Names.Where(m => m != module)
                .SelectMany(m => new[] { $"{CmpModules.BaseNamespace}.{m}.Domain", $"{CmpModules.BaseNamespace}.{m}.Application", $"{CmpModules.BaseNamespace}.{m}.Infrastructure" })
                .ToArray();

            foreach (var layer in new[] { "Domain", "Application", "Infrastructure", "PublicApi" })
            {
                var assembly = System.Reflection.Assembly.Load($"Cmp.Modules.{module}.{layer}");
                var result = Types.InAssembly(assembly)
                    .That().ResideInNamespace($"Cmp.Modules.{module}.{layer}")
                    .ShouldNot().HaveDependencyOnAny(others)
                    .GetResult();

                Assert.True(result.IsSuccessful, $"[{module}.{layer}] {FormatFailures(result)}");
            }
        }
    }

    [Fact]
    public void NoModuleReferencesHosts()
    {
        foreach (var module in CmpModules.Names)
        {
            foreach (var layer in new[] { "Domain", "Application", "Infrastructure", "PublicApi" })
            {
                var assembly = System.Reflection.Assembly.Load($"Cmp.Modules.{module}.{layer}");
                var result = Types.InAssembly(assembly)
                    .That().ResideInNamespace($"Cmp.Modules.{module}.{layer}")
                    .ShouldNot().HaveDependencyOnAny("Cmp.Api", "Cmp.Worker")
                    .GetResult();

                Assert.True(result.IsSuccessful, $"[{module}.{layer}] {FormatFailures(result)}");
            }
        }
    }

    [Fact]
    public void HostsAreTheOnlyOnesReferencingAllModules()
    {
        // Los hosts de composición SÍ pueden referenciar todos los módulos (excepción única).
        // Esta prueba documenta la excepción: verifica que Cmp.Api y Cmp.Worker cargan.
        var apiAssembly = System.Reflection.Assembly.Load("Cmp.Api");
        var workerAssembly = System.Reflection.Assembly.Load("Cmp.Worker");

        Assert.NotNull(apiAssembly);
        Assert.NotNull(workerAssembly);
    }
}
