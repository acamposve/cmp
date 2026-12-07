#!/usr/bin/env bash
# W0-T1 — Corrige la referencia rota "modules$m" en los csproj de pruebas.
set -euo pipefail
cd "$(dirname "$0")/../.."

for f in tests/modules/Cmp.Modules.*.Tests/*.csproj; do
  sed -i 's|modules\$m|modules|g' "$f"
done

echo "Fixed. Remaining broken refs:"
grep -l 'modules\$m' tests/modules/*/*.csproj 2>/dev/null || echo "(none)"
