#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.." || exit 1

echo "== Validación de contratos CMP =="

if command -v spectral >/dev/null 2>&1; then
  spectral lint contracts/openapi/v1/cmp-api.v1.yaml
else
  echo "INFO: Spectral no está instalado; Cmp.ContractTests valida la estructura OpenAPI con YamlDotNet."
fi

if command -v oasdiff >/dev/null 2>&1; then
  if [ -n "${OASDIFF_BASE_SPEC:-}" ]; then
    oasdiff breaking "$OASDIFF_BASE_SPEC" contracts/openapi/v1/cmp-api.v1.yaml
  else
    echo "INFO: OASDIFF_BASE_SPEC no está definido; no hay una especificación base para comparar."
  fi
else
  echo "INFO: oasdiff no está instalado; se omite la comprobación de compatibilidad."
fi

dotnet test tests/contracts/Cmp.ContractTests/Cmp.ContractTests.csproj

echo "== Validación de contratos: OK =="
