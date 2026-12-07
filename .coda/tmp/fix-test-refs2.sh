#!/usr/bin/env bash
# W0-T1 — Restaura el folder del módulo en las referencias de los csproj de pruebas.
# Ruta correcta: ..\..\..\src\modules\<Modulo>\Cmp.Modules.<Modulo>.Application\...
set -euo pipefail
cd "$(dirname "$0")/../.."

for f in tests/modules/Cmp.Modules.*.Tests/*.csproj; do
  base=$(basename "$f" .csproj)            # p.ej. Cmp.Modules.Companies.Tests
  mod=${base#Cmp.Modules.}                 # Companies.Tests
  mod=${mod%.Tests}                        # Companies
  sed -i "s|src\\\\modules\\\\Cmp.Modules.|src\\\\modules\\\\$mod\\\\Cmp.Modules.|g" "$f"
done

echo "Fixed. Sample from Companies:"
grep ProjectReference tests/modules/Cmp.Modules.Companies.Tests/Cmp.Modules.Companies.Tests.csproj
