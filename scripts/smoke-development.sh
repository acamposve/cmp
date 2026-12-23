#!/usr/bin/env bash
# Despliega el artefacto publicado del API en un entorno Development efímero y
# ejecuta los smoke tests post-despliegue (Doc 17 §4.2): roles y migraciones SQL
# sobre PostgreSQL real, bucket en MinIO y sondas /health/live y /health/ready.
#
# Uso: scripts/smoke-development.sh <directorio-publicado-del-API>
set -euo pipefail

PUBLISH_DIR="${1:?Uso: $0 <directorio-publicado-del-API>}"
PG_PORT="${SMOKE_PG_PORT:-55432}"
S3_PORT="${SMOKE_S3_PORT:-59000}"
API_PORT="${SMOKE_API_PORT:-58080}"
PG="cmp-smoke-postgres-$$"
S3="cmp-smoke-minio-$$"
LOG="$(mktemp)"
BASE="http://localhost:${API_PORT}"
API_PID=""
# Contraseña local de los roles de scripts/init-db-roles.sql; muere con el contenedor.
DB_PASSWORD="cmp_local_dev"

cleanup() {
  status=$?
  [ -z "$API_PID" ] || kill "$API_PID" 2>/dev/null || true
  docker rm -f "$PG" "$S3" >/dev/null 2>&1 || true
  if [ "$status" -ne 0 ]; then
    echo "--- Últimas líneas del API ---"
    tail -n 40 "$LOG"
  fi
  rm -f "$LOG"
}
trap cleanup EXIT

# retry <intentos> <comando...>: un intento por segundo; termina si el API ha caído.
retry() {
  local attempts="$1"; shift
  for _ in $(seq "$attempts"); do
    if "$@" >/dev/null 2>&1; then return 0; fi
    if [ -n "$API_PID" ] && ! kill -0 "$API_PID" 2>/dev/null; then
      echo "::error::El API terminó antes de responder."
      return 1
    fi
    sleep 1
  done
  echo "::error::Sin respuesta tras ${attempts} s: $*"
  return 1
}

expect_status() {
  local expected="$1" path="$2" actual
  actual="$(curl -s -o /dev/null -w '%{http_code}' "${BASE}${path}")"
  echo "GET ${path} -> ${actual} (esperado ${expected})"
  [ "$actual" = "$expected" ]
}

docker run -d --name "$PG" -p "127.0.0.1:${PG_PORT}:5432" \
  -e POSTGRES_USER=cmp_admin -e POSTGRES_PASSWORD="$DB_PASSWORD" -e POSTGRES_DB=cmp \
  postgres:17-alpine >/dev/null
docker run -d --name "$S3" -p "127.0.0.1:${S3_PORT}:9000" --entrypoint sh \
  -e MINIO_ROOT_USER=cmp_smoke -e MINIO_ROOT_PASSWORD="$DB_PASSWORD" \
  elestio/minio:latest -c 'mkdir -p /data/cmp-documents && exec minio server /data' >/dev/null

# Por TCP: durante la inicialización el servidor solo escucha en el socket local.
retry 60 docker exec "$PG" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp

psql_as() {
  docker exec -i -e PGPASSWORD="$DB_PASSWORD" -e PGOPTIONS='-c client_min_messages=error' "$PG" \
    psql -h 127.0.0.1 -U "$1" -d cmp -v ON_ERROR_STOP=1 -q
}

psql_as cmp_admin < scripts/init-db-roles.sql
# Las migraciones usan CREATE SCHEMA IF NOT EXISTS, que exige CREATE en la base.
echo 'GRANT CREATE ON DATABASE cmp TO cmp_migrator;' | psql_as cmp_admin
for migration in src/modules/*/*.Infrastructure/Migrations/*.sql; do
  echo "Migración: $(basename "$migration")"
  psql_as cmp_migrator < "$migration"
done

ASPNETCORE_ENVIRONMENT=Development \
ASPNETCORE_URLS="$BASE" \
ConnectionStrings__Default="Host=127.0.0.1;Port=${PG_PORT};Database=cmp;Username=cmp_app;Password=${DB_PASSWORD}" \
Documents__Storage__ServiceUrl="http://127.0.0.1:${S3_PORT}" \
Documents__Storage__AccessKey=cmp_smoke \
Documents__Storage__SecretKey="$DB_PASSWORD" \
Documents__Storage__BucketName=cmp-documents \
  dotnet "${PUBLISH_DIR}/Cmp.Api.dll" >"$LOG" 2>&1 &
API_PID=$!

retry 60 curl -fsS "${BASE}/health/live"
retry 30 curl -fsS "${BASE}/health/ready"
expect_status 200 /health/live
expect_status 200 /health/ready
# Un endpoint de negocio sin token debe rechazar la petición, no fallar.
expect_status 401 /api/v1/administration/dashboard
echo "Smoke tests de Development: OK"
