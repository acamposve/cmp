#!/usr/bin/env bash
# W0-T1 — Placeholders para que los proyectos vacíos compilen y sean visibles.
set -euo pipefail
cd "$(dirname "$0")/../.."

echo "// Placeholder — se implementa en W0-T2 (BuildingBlocks Core)." > src/buildingblocks/Cmp.BuildingBlocks.Domain/Placeholder.cs
echo "// Placeholder — se implementa en W0-T2 (BuildingBlocks Core)." > src/buildingblocks/Cmp.BuildingBlocks.Application/Placeholder.cs
echo "// Placeholder — se implementa en W0-T3 (RLS Interceptor & OTel)." > src/buildingblocks/Cmp.BuildingBlocks.Infrastructure/Placeholder.cs
echo "// Placeholder — se implementa en W0-T5 (Contratos Raíz)." > src/buildingblocks/Cmp.BuildingBlocks.Contracts/Placeholder.cs
echo "// Placeholder — se implementa en W0-T5 (Contratos Root Contracts)." > src/buildingblocks/Cmp.BuildingBlocks.EventContracts/Placeholder.cs

for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Domain/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Application/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.Infrastructure/Placeholder.cs"
  echo "// Placeholder — se implementa según el Tracker (Wave 1-4)." > "src/modules/$m/Cmp.Modules.$m.PublicApi/Placeholder.cs"
  echo "// Placeholder — pruebas del módulo $m (matriz U*)." > "tests/modules/Cmp.Modules.$m.Tests/Placeholder.cs"
done

echo "Placeholders created."
