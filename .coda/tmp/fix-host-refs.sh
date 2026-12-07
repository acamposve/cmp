#!/usr/bin/env bash
# W0-T1 — Corrige las rutas relativas de los hosts hacia los módulos.
# Cmp.Api está en src/api/Cmp.Api/ → módulos en ..\..\modules\...
# Cmp.Worker está en src/worker/Cmp.Worker/ → módulos en ..\..\modules\...
set -euo pipefail
cd "$(dirname "$0")/../.."

sed -i 's|Include="..\\modules\\|Include="..\\..\\modules\\|g' src/api/Cmp.Api/Cmp.Api.csproj
sed -i 's|Include="..\\..\\src\\modules\\|Include="..\\..\\modules\\|g' src/worker/Cmp.Worker/Cmp.Worker.csproj

echo "Cmp.Api sample:"
grep "Companies" src/api/Cmp.Api/Cmp.Api.csproj | head -2
echo "Cmp.Worker sample:"
grep "Companies" src/worker/Cmp.Worker/Cmp.Worker.csproj | head -2
