#!/usr/bin/env bash
# W0-T4: añade a Cmp.ArchitectureTests las referencias a los 64 proyectos de
# módulos + BuildingBlocks + hosts, para poder cargar todos los ensamblados.
cd "$(dirname "$0")/../.." || exit 1

CSPROJ="tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj"

MODULES="Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration"
LAYERS="Domain Application Infrastructure PublicApi"

# Elimina ItemGroup de ProjectReferences previo (se regenera completo).
python - "$CSPROJ" <<'PYEOF' 2>/dev/null || true
PYEOF

# Reconstruye el csproj completo.
{
  echo '<Project Sdk="Microsoft.NET.Sdk">'
  echo '  <PropertyGroup>'
  echo '    <IsPackable>false</IsPackable>'
  echo '  </PropertyGroup>'
  echo '  <ItemGroup>'
  echo '    <PackageReference Include="Microsoft.NET.Test.Sdk" />'
  echo '    <PackageReference Include="NetArchTest.Rules" />'
  echo '    <PackageReference Include="xunit" />'
  echo '    <PackageReference Include="xunit.runner.visualstudio" />'
  echo '    <PackageReference Include="coverlet.collector" />'
  echo '  </ItemGroup>'
  echo '  <ItemGroup>'
  for b in Domain Application Infrastructure Contracts EventContracts; do
    echo "    <ProjectReference Include=\"..\\..\\src\\buildingblocks\\Cmp.BuildingBlocks.$b\\Cmp.BuildingBlocks.$b.csproj\" />"
  done
  echo '  </ItemGroup>'
  echo '  <ItemGroup>'
  for m in $MODULES; do
    for l in $LAYERS; do
      echo "    <ProjectReference Include=\"..\\..\\src\\modules\\$m\\Cmp.Modules.$m.$l\\Cmp.Modules.$m.$l.csproj\" />"
    done
  done
  echo '  </ItemGroup>'
  echo '  <ItemGroup>'
  echo '    <ProjectReference Include="..\..\src\api\Cmp.Api\Cmp.Api.csproj" />'
  echo '    <ProjectReference Include="..\..\src\worker\Cmp.Worker\Cmp.Worker.csproj" />'
  echo '  </ItemGroup>'
  echo '</Project>'
} > "$CSPROJ"
echo "csproj updated"
