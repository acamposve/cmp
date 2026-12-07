#!/usr/bin/env bash
# W0-T6: estructura modular del frontend administrativo (Doc 16 §2.2).
cd "$(dirname "$0")/../.." || exit 1
F="src/frontend/src"

mkdir -p "$F/app" \
         "$F/app-platform" \
         "$F/app-company" \
         "$F/shared/api/generated" \
         "$F/shared/auth" \
         "$F/shared/i18n-es" \
         "$F/shared/formatting" \
         "$F/shared/permissions" \
         "$F/shared/components" \
         e2e

# Marcadores de módulo (los archivos reales llegan con las Waves 1-4).
for d in app app-platform app-company shared/auth shared/i18n-es shared/permissions shared/components; do
  name=$(echo "$d" | tr '/' '-' | tr -d '_')
  cat > "$F/$d/.gitkeep" <<EOF
# Módulo $d — se implementa según Doc 16 §2.2 y el Tracker (Waves 1-4).
EOF
done

cat > "$F/shared/api/README.md" <<'EOF'
# shared/api — Cliente HTTP tipado

**Prohibido escribir archivos de API a mano.** Todo el cliente se genera desde
`contracts/openapi/v1/cmp-api.v1.yaml` con `npm run generate:api` (openapi-typescript).
El workflow `frontend-ci` verifica que los archivos generados estén sincronizados.

- `schema.d.ts` — tipos generados (no editar).
- `client.ts` — instancia de fetch tipada con manejo de ProblemDetails RFC 9457.
EOF

cat > "$F/shared/auth/README.md" <<'EOF'
# shared/auth — Seguridad de sesión (Doc 16 §4)

- Access Token (5-15 min): SOLO en memoria. Prohibido localStorage/sessionStorage.
- Refresh Token: cookie HttpOnly; Secure; SameSite=Strict con protección CSRF.
- Contexto de empresa: company_id del JWT contextual; nunca del frontend.
EOF

echo "frontend tree created"
