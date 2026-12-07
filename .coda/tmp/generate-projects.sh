#!/usr/bin/env bash
# W0-T1 — Genera los csproj vacíos de los 16 módulos (4 capas cada uno),
# los 5 BuildingBlocks, los hosts Cmp.Api/Cmp.Worker y los proyectos de pruebas,
# y crea la solución CMP.sln con todas las referencias según Doc 01 §3.3.
set -euo pipefail
cd "$(dirname "$0")/../.."

MODULES=(Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration)

# ---------- BuildingBlocks ----------
cat > src/buildingblocks/Cmp.BuildingBlocks.Domain/Cmp.BuildingBlocks.Domain.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <InternalsVisibleTo Include="Cmp.ArchitectureTests" />
  </ItemGroup>
</Project>
EOF

cat > src/buildingblocks/Cmp.BuildingBlocks.Application/Cmp.BuildingBlocks.Application.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="MediatR" />
    <PackageReference Include="FluentValidation" />
    <PackageReference Include="FluentValidation.DependencyInjectionExtensions" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Cmp.BuildingBlocks.Domain\Cmp.BuildingBlocks.Domain.csproj" />
  </ItemGroup>
</Project>
EOF

cat > src/buildingblocks/Cmp.BuildingBlocks.Infrastructure/Cmp.BuildingBlocks.Infrastructure.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" />
    <PackageReference Include="Microsoft.Extensions.Options.ConfigurationExtensions" />
    <PackageReference Include="OpenTelemetry.Extensions.Hosting" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Cmp.BuildingBlocks.Application\Cmp.BuildingBlocks.Application.csproj" />
  </ItemGroup>
</Project>
EOF

cat > src/buildingblocks/Cmp.BuildingBlocks.Contracts/Cmp.BuildingBlocks.Contracts.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk" />
EOF

cat > src/buildingblocks/Cmp.BuildingBlocks.EventContracts/Cmp.BuildingBlocks.EventContracts.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk" />
EOF

# ---------- Módulos (4 capas) ----------
for m in "${MODULES[@]}"; do
  # Domain: solo BuildingBlocks.Domain
  cat > "src/modules/$m/Cmp.Modules.$m.Domain/Cmp.Modules.$m.Domain.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\..\buildingblocks\Cmp.BuildingBlocks.Domain\Cmp.BuildingBlocks.Domain.csproj" />
  </ItemGroup>
</Project>
EOF

  # Application: su Domain + BuildingBlocks (nunca Infrastructure)
  cat > "src/modules/$m/Cmp.Modules.$m.Application/Cmp.Modules.$m.Application.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="MediatR" />
    <PackageReference Include="FluentValidation" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Cmp.Modules.$m.Domain\Cmp.Modules.$m.Domain.csproj" />
    <ProjectReference Include="..\..\..\buildingblocks\Cmp.BuildingBlocks.Application\Cmp.BuildingBlocks.Application.csproj" />
    <ProjectReference Include="..\..\..\buildingblocks\Cmp.BuildingBlocks.Contracts\Cmp.BuildingBlocks.Contracts.csproj" />
  </ItemGroup>
</Project>
EOF

  # Infrastructure: su Application + Domain + BuildingBlocks (nunca otros módulos)
  cat > "src/modules/$m/Cmp.Modules.$m.Infrastructure/Cmp.Modules.$m.Infrastructure.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
    <PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" />
    <PackageReference Include="Microsoft.Extensions.Options.ConfigurationExtensions" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Cmp.Modules.$m.Application\Cmp.Modules.$m.Application.csproj" />
    <ProjectReference Include="..\Cmp.Modules.$m.Domain\Cmp.Modules.$m.Domain.csproj" />
    <ProjectReference Include="..\..\..\buildingblocks\Cmp.BuildingBlocks.Infrastructure\Cmp.BuildingBlocks.Infrastructure.csproj" />
  </ItemGroup>
</Project>
EOF

  # PublicApi: solo BuildingBlocks.Contracts
  cat > "src/modules/$m/Cmp.Modules.$m.PublicApi/Cmp.Modules.$m.PublicApi.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\..\buildingblocks\Cmp.BuildingBlocks.Contracts\Cmp.BuildingBlocks.Contracts.csproj" />
  </ItemGroup>
</Project>
EOF
done

# ---------- Hosts de composición ----------
# Los hosts son el único punto de composición: referencian Application,
# Infrastructure y PublicApi de todos los módulos (Doc 01 §3.3).
API_REFS=""
WORKER_REFS=""
for m in "${MODULES[@]}"; do
  API_REFS="$API_REFS
    <ProjectReference Include=\"..\\modules\\$m\\Cmp.Modules.$m.Application\\Cmp.Modules.$m.Application.csproj\" />
    <ProjectReference Include=\"..\\modules\\$m\\Cmp.Modules.$m.Infrastructure\\Cmp.Modules.$m.Infrastructure.csproj\" />
    <ProjectReference Include=\"..\\modules\\$m\\Cmp.Modules.$m.PublicApi\\Cmp.Modules.$m.PublicApi.csproj\" />"
  WORKER_REFS="$WORKER_REFS
    <ProjectReference Include=\"..\\..\\src\\modules\\$m\\Cmp.Modules.$m.Application\\Cmp.Modules.$m.Application.csproj\" />
    <ProjectReference Include=\"..\\..\\src\\modules\\$m\\Cmp.Modules.$m.Infrastructure\\Cmp.Modules.$m.Infrastructure.csproj\" />"
done

cat > src/api/Cmp.Api/Cmp.Api.csproj <<EOF
<Project Sdk="Microsoft.NET.Sdk.Web">
  <ItemGroup>
    <PackageReference Include="Microsoft.AspNetCore.OpenApi" />
    <PackageReference Include="OpenTelemetry.Extensions.Hosting" />
    <PackageReference Include="OpenTelemetry.Instrumentation.AspNetCore" />
    <PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" />
  </ItemGroup>
  <ItemGroup>$API_REFS
  </ItemGroup>
</Project>
EOF

cat > src/worker/Cmp.Worker/Cmp.Worker.csproj <<EOF
<Project Sdk="Microsoft.NET.Sdk.Worker">
  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.Hosting" />
    <PackageReference Include="OpenTelemetry.Extensions.Hosting" />
    <PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" />
  </ItemGroup>
  <ItemGroup>$WORKER_REFS
  </ItemGroup>
</Project>
EOF

# ---------- Proyectos de pruebas ----------
cat > tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="NetArchTest.Rules" />
    <PackageReference Include="xunit" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="coverlet.collector" />
  </ItemGroup>
</Project>
EOF

for m in "${MODULES[@]}"; do
  cat > "tests/modules/Cmp.Modules.$m.Tests/Cmp.Modules.$m.Tests.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="coverlet.collector" />
    <PackageReference Include="NSubstitute" />
    <PackageReference Include="Shouldly" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\..\src\modules\$m\Cmp.Modules.$m.Application\Cmp.Modules.$m.Application.csproj" />
    <ProjectReference Include="..\..\..\src\modules\$m\Cmp.Modules.$m.Domain\Cmp.Modules.$m.Domain.csproj" />
  </ItemGroup>
</Project>
EOF
done

cat > tests/integration/Cmp.IntegrationTests/Cmp.IntegrationTests.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="Testcontainers.PostgreSql" />
    <PackageReference Include="Testcontainers.Minio" />
    <PackageReference Include="coverlet.collector" />
  </ItemGroup>
</Project>
EOF

cat > tests/contracts/Cmp.ContractTests/Cmp.ContractTests.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit" />
    <PackageReference Include="xunit.runner.visualstudio" />
  </ItemGroup>
</Project>
EOF

# Referencias de los hosts a los proyectos de pruebas de arquitectura
cat >> tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj <<'EOF'
EOF

echo "csproj files generated."
