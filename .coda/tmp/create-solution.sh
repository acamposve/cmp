#!/usr/bin/env bash
# W0-T1 — Crea CMP.sln con todos los proyectos y añade los Program.cs / placeholders.
set -euo pipefail
cd "$(dirname "$0")/../.."

# ---------- Solución ----------
dotnet new sln -n CMP

# BuildingBlocks
dotnet sln add \
  src/buildingblocks/Cmp.BuildingBlocks.Domain/Cmp.BuildingBlocks.Domain.csproj \
  src/buildingblocks/Cmp.BuildingBlocks.Application/Cmp.BuildingBlocks.Application.csproj \
  src/buildingblocks/Cmp.BuildingBlocks.Infrastructure/Cmp.BuildingBlocks.Infrastructure.csproj \
  src/buildingblocks/Cmp.BuildingBlocks.Contracts/Cmp.BuildingBlocks.Contracts.csproj \
  src/buildingblocks/Cmp.BuildingBlocks.EventContracts/Cmp.BuildingBlocks.EventContracts.csproj

# Módulos (4 capas × 16)
ARGS=()
for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  ARGS+=(
    "src/modules/$m/Cmp.Modules.$m.Domain/Cmp.Modules.$m.Domain.csproj"
    "src/modules/$m/Cmp.Modules.$m.Application/Cmp.Modules.$m.Application.csproj"
    "src/modules/$m/Cmp.Modules.$m.Infrastructure/Cmp.Modules.$m.Infrastructure.csproj"
    "src/modules/$m/Cmp.Modules.$m.PublicApi/Cmp.Modules.$m.PublicApi.csproj"
  )
done
dotnet sln add "${ARGS[@]}"

# Hosts
dotnet sln add src/api/Cmp.Api/Cmp.Api.csproj src/worker/Cmp.Worker/Cmp.Worker.csproj

# Pruebas
dotnet sln add tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj
dotnet sln add tests/integration/Cmp.IntegrationTests/Cmp.IntegrationTests.csproj
dotnet sln add tests/contracts/Cmp.ContractTests/Cmp.ContractTests.csproj

TARGS=()
for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  TARGS+=("tests/modules/Cmp.Modules.$m.Tests/Cmp.Modules.$m.Tests.csproj")
done
dotnet sln add "${TARGS[@]}"

# ---------- Program.cs de los hosts ----------
cat > src/api/Cmp.Api/Program.cs <<'EOF'
var builder = WebApplication.CreateBuilder(args);

// W0-T1: host de composición sin lógica. Los módulos registran sus servicios
// y exponen sus endpoints vía Map<Dominio>Endpoints() en waves posteriores.
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

app.Run();
EOF

cat > src/worker/Cmp.Worker/Program.cs <<'EOF'
var builder = Host.CreateApplicationBuilder(args);

// W0-T1: host de composición sin lógica. El Outbox Poller y los jobs
// programados se registran en waves posteriores (W2-T3, W3-T3).
builder.Services.AddHostedService<Worker>();

var app = builder.Build();
app.Run();

public partial class Worker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
EOF

cat > src/worker/Cmp.Worker/appsettings.json <<'EOF'
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.Hosting.Lifetime": "Information"
    }
  }
}
EOF

cat > src/api/Cmp.Api/appsettings.json <<'EOF'
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*"
}
EOF

# ---------- Placeholders para que los proyectos vacíos compilen ----------
# BuildingBlocks
echo "// Placeholder — se implementa en W0-T2 (BuildingBlocks Core)." > src/buildingblocks/Cmp.BuildingBlocks.Domain/Placeholder.cs
echo "// Placeholder — se implementa en W0-T2 (BuildingBlocks Core)." > src/buildingblocks/Cmp.BuildingBlocks.Application/Placeholder.cs
echo "// Placeholder — se implementa en W0-T3 (RLS Interceptor & OTel)." > src/buildingblocks/Cmp.BuildingBlocks.Infrastructure/Placeholder.cs
echo "// Placeholder — se implementa en W0-T5 (Contratos Raíz)." > src/buildingblocks/Cmp.BuildingBlocks.Contracts/Placeholder.cs
echo "// Placeholder — se implementa en W0-T5 (Contratos Raíz)." > src/buildingblocks/Cmp.BuildingBlocks.EventContracts/Placeholder.cs

# Módulos
for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Domain/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Application/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Infrastructure/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.PublicApi/Placeholder.cs"
  echo "// Placeholder — pruebas del módulo $m (matriz U*)." > "tests/modules/Cmp.Modules.$m.Tests/Placeholder.cs"
done

echo "tests/architecture/Cmp.ArchitectureTests/ModuleBoundaryTests.cs" # se crea aparte
echo "Solution and hosts created."
