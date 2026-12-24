#!/usr/bin/env bash
# ============================================================================
# scripts/migrate-database.sh — Migraciones expand-and-contract con cmp_migrator
# (Doc 15 §3.2, Doc 17 §3.3; W4-T8).
#
# Aplica las migraciones SQL de los módulos con el rol de mínimo privilegio
# cmp_migrator (único rol con CREATE/DDL; Doc 01 §5.6). Soporta el patrón
# expand-and-contract (Doc 17 §3.3):
#
#   Fase expand    (por defecto): aplica TODAS las migraciones pendientes.
#   Fase contract  (--contract): ejecuta SOLO los scripts de contracción
#                  (deploy/migrations/contract/*.sql) tras verificar que
#                  ninguna instancia activa depende de lo expandido.
#
# Idempotencia: registra cada script aplicado en cmp_migrations.schema_history
# y no lo reaplica. Orden determinista: por nombre de fichero (convención
# NNNN_descripcion.sql).
#
# Variables de entorno:
#   PGHOST / PGPORT / PGDATABASE / PGMIGRATOR_USER / PGMIGRATOR_PASSWORD
#   (o CMP_MIGRATION_CONN si se prefiere una cadena completa)
#   CONTRACT_DIR  (opcional; por defecto deploy/migrations/contract)
#
# Uso:
#   bash scripts/migrate-database.sh              # fase expand
#   bash scripts/migrate-database.sh --contract   # fase contract
# ============================================================================
set -euo pipefail

PHASE="expand"
if [ "${1:-}" = "--contract" ]; then
  PHASE="contract"
elif [ -n "${1:-}" ]; then
  echo "Uso: $0 [--contract]" >&2
  exit 64
fi

if [ "$PHASE" = "contract" ] && [ "${CONTRACT_APPROVED:-}" != "true" ]; then
  echo "ERROR: la fase CONTRACT requiere CONTRACT_APPROVED=true tras confirmar que ninguna instancia usa el esquema antiguo." >&2
  exit 64
fi

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CONTRACT_DIR="${CONTRACT_DIR:-$REPO_ROOT/deploy/migrations/contract}"

# ---------------------------------------------------------------------------
# Conexión: el rol cmp_migrator es el ÚNICO con DDL (Doc 01 §5.6).
# ---------------------------------------------------------------------------
if [ -n "${CMP_MIGRATION_CONN:-}" ]; then
  CONN_ARGS=(-d "$CMP_MIGRATION_CONN")
else
  : "${PGHOST:?Falta PGHOST}" "${PGDATABASE:?Falta PGDATABASE}" \
    "${PGMIGRATOR_USER:?Falta PGMIGRATOR_USER}" "${PGMIGRATOR_PASSWORD:?Falta PGMIGRATOR_PASSWORD}"
  CONN_ARGS=(-h "$PGHOST" -p "${PGPORT:-5432}" -U "$PGMIGRATOR_USER" -d "$PGDATABASE")
fi
export PGPASSWORD="${PGMIGRATOR_PASSWORD:-}"

psql_migrator() {
  psql "${CONN_ARGS[@]}" -v ON_ERROR_STOP=1 -q "$@"
}

# ---------------------------------------------------------------------------
# Historial de migraciones (idempotencia). El esquema cmp_migrations es el
# único objeto que cmp_migrator crea fuera de los esquemas cmp_*.
# ---------------------------------------------------------------------------
psql_migrator <<'SQL'
CREATE SCHEMA IF NOT EXISTS cmp_migrations;
CREATE TABLE IF NOT EXISTS cmp_migrations.schema_history (
    script        text        PRIMARY KEY,
    phase         text        NOT NULL CHECK (phase IN ('expand', 'contract')),
    applied_at    timestamptz NOT NULL DEFAULT now(),
    applied_by    text        NOT NULL DEFAULT current_user,
    duration_ms   integer     NOT NULL
);
SQL

applied() {
  psql "${CONN_ARGS[@]}" -tA -c \
    "SELECT 1 FROM cmp_migrations.schema_history WHERE script = '$1' AND phase = '$2'" \
    | grep -q 1
}

record() {
  psql "${CONN_ARGS[@]}" -q -c \
    "INSERT INTO cmp_migrations.schema_history (script, phase, duration_ms) VALUES ('$1', '$2', $3)"
}

run_script() {
  local script="$1" phase="$2"
  local start end duration
  echo "[$phase] Aplicando: $(basename "$script")"
  start=$(date +%s%3N)
  psql_migrator -f "$script"
  end=$(date +%s%3N)
  duration=$((end - start))
  record "$(basename "$script")" "$phase" "$duration"
}

# ---------------------------------------------------------------------------
# Fase EXPAND: migraciones de módulos (solo añaden; jamás rompen la versión
# anterior). Orden: init-db-roles ya aplicado por el bootstrap del host.
# ---------------------------------------------------------------------------
if [ "$PHASE" = "expand" ]; then
  echo "=== Fase EXPAND: migraciones de módulos (cmp_migrator) ==="

  # El rol cmp_migrator necesita CREATE en la base para CREATE SCHEMA IF NOT
  # EXISTS (mismo requisito que smoke-development.sh).
  psql_migrator -c "SELECT 1" >/dev/null

  count=0
  for migration in "$REPO_ROOT"/src/modules/*/*.Infrastructure/Migrations/*.sql; do
    [ -f "$migration" ] || continue
    name="$(basename "$migration")"
    if applied "$name" expand; then
      echo "[expand] Ya aplicada: $name"
      continue
    fi
    run_script "$migration" expand
    count=$((count + 1))
  done
  echo "=== EXPAND completado: $count migración(es) nuevas ==="
  exit 0
fi

# ---------------------------------------------------------------------------
# Fase CONTRACT: scripts de contracción (deploy/migrations/contract/*.sql).
# Solo se ejecutan bajo demanda, tras verificar que ninguna instancia activa
# depende de las columnas/objetos expandidos (Doc 17 §3.3 regla 3).
# ---------------------------------------------------------------------------
echo "=== Fase CONTRACT: scripts de contracción ==="
if [ ! -d "$CONTRACT_DIR" ]; then
  echo "Sin directorio de contracción ($CONTRACT_DIR); nada que hacer."
  exit 0
fi

count=0
for script in "$CONTRACT_DIR"/*.sql; do
  [ -f "$script" ] || continue
  name="$(basename "$script")"
  if applied "$name" contract; then
    echo "[contract] Ya aplicado: $name"
    continue
  fi
  run_script "$script" contract
  count=$((count + 1))
done
echo "=== CONTRACT completado: $count script(s) ==="
