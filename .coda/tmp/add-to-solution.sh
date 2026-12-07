#!/usr/bin/env bash
# W0-T1 — Añade todos los proyectos a CMP.slnx con --in-root (sin solution folders).
set -euo pipefail
cd "$(dirname "$0")/../.."

add() { dotnet sln add --in-root "$1" >/dev/null && echo "added: $1"; }

add src/buildingblocks/Cmp.BuildingBlocks.Domain/Cmp.BuildingBlocks.Domain.csproj
add src/buildingblocks/Cmp.BuildingBlocks.Application/Cmp.BuildingBlocks.Application.csproj
add src/buildingblocks/Cmp.BuildingBlocks.Infrastructure/Cmp.BuildingBlocks.Infrastructure.csproj
add src/buildingblocks/Cmp.BuildingBlocks.Contracts/Cmp.BuildingBlocks.Contracts.csproj
add src/buildingblocks/Cmp.BuildingBlocks.EventContracts/Cmp.BuildingBlocks.EventContracts.csproj

for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  add "src/modules/$m/Cmp.Modules.$m.Domain/Cmp.Modules.$m.Domain.csproj"
  add "src/modules/$m/Cmp.Modules.$m.Application/Cmp.Modules.$m.Application.csproj"
  add "src/modules/$m/Cmp.Modules.$m.Infrastructure/Cmp.Modules.$m.Infrastructure.csproj"
  add "src/modules/$m/Cmp.Modules.$m.PublicApi/Cmp.Modules.$m.PublicApi.csproj"
  add "tests/modules/Cmp.Modules.$m.Tests/Cmp.Modules.$m.Tests.csproj"
done

add src/api/Cmp.Api/Cmp.Api.csproj
add src/worker/Cmp.Worker/Cmp.Worker.csproj
add tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj
add tests/integration/Cmp.IntegrationTests/Cmp.IntegrationTests.csproj
add tests/contracts/Cmp.ContractTests/Cmp.ContractTests.csproj

echo "All projects added."
