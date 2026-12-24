#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
COMPOSE_FILE="$REPO_ROOT/deploy/staging/docker-compose.staging.yml"
ENV_FILE="${STAGING_ENV_FILE:-$REPO_ROOT/deploy/staging/.env}"
DEPLOY_API_IMAGE="${API_IMAGE:-}"
DEPLOY_WORKER_IMAGE="${WORKER_IMAGE:-}"
DEPLOY_FRONTEND_IMAGE="${FRONTEND_IMAGE:-}"

if [ ! -f "$ENV_FILE" ]; then
  echo "ERROR: falta el fichero de configuración Staging: $ENV_FILE" >&2
  exit 64
fi

# The deployment host owns this restricted, operator-managed dotenv file.
set -a
. "$ENV_FILE"
set +a

: "${POSTGRES_ADMIN_USER:?Falta POSTGRES_ADMIN_USER}" \
  "${POSTGRES_ADMIN_PASSWORD:?Falta POSTGRES_ADMIN_PASSWORD}" \
  "${POSTGRES_DB:=cmp}" \
  "${POSTGRES_PORT:=5433}" \
  "${MINIO_ROOT_USER:?Falta MINIO_ROOT_USER}" \
  "${MINIO_ROOT_PASSWORD:?Falta MINIO_ROOT_PASSWORD}" \
  "${CMP_APP_PASSWORD:?Falta CMP_APP_PASSWORD}" \
  "${CMP_WORKER_PASSWORD:?Falta CMP_WORKER_PASSWORD}" \
  "${PGMIGRATOR_USER:=cmp_migrator}" \
  "${PGMIGRATOR_PASSWORD:?Falta PGMIGRATOR_PASSWORD}" \
  "${DOCUMENTS_STORAGE_ACCESS_KEY:?Falta DOCUMENTS_STORAGE_ACCESS_KEY}" \
  "${DOCUMENTS_STORAGE_SECRET_KEY:?Falta DOCUMENTS_STORAGE_SECRET_KEY}" \
  "${IDENTITY_PEPPER:?Falta IDENTITY_PEPPER}" \
  "${PLATFORM_ADMIN_EMAIL:?Falta PLATFORM_ADMIN_EMAIL}" \
  "${API_IMAGE:?Falta API_IMAGE}" \
  "${WORKER_IMAGE:?Falta WORKER_IMAGE}" \
  "${FRONTEND_IMAGE:?Falta FRONTEND_IMAGE}"

[ -z "$DEPLOY_API_IMAGE" ] || API_IMAGE="$DEPLOY_API_IMAGE"
[ -z "$DEPLOY_WORKER_IMAGE" ] || WORKER_IMAGE="$DEPLOY_WORKER_IMAGE"
[ -z "$DEPLOY_FRONTEND_IMAGE" ] || FRONTEND_IMAGE="$DEPLOY_FRONTEND_IMAGE"

if [ "$PGMIGRATOR_USER" != "cmp_migrator" ]; then
  echo "ERROR: PGMIGRATOR_USER debe ser cmp_migrator." >&2
  exit 64
fi

if [[ ! "$POSTGRES_DB" =~ ^[A-Za-z0-9_]+$ ]]; then
  echo "ERROR: POSTGRES_DB solo puede contener letras, números y guion bajo." >&2
  exit 64
fi

for value in \
  "$POSTGRES_ADMIN_PASSWORD" "$CMP_APP_PASSWORD" "$CMP_WORKER_PASSWORD" \
  "$PGMIGRATOR_PASSWORD" "$MINIO_ROOT_PASSWORD" \
  "$DOCUMENTS_STORAGE_ACCESS_KEY" "$DOCUMENTS_STORAGE_SECRET_KEY" \
  "$IDENTITY_PEPPER" "$API_IMAGE" "$WORKER_IMAGE" "$FRONTEND_IMAGE"; do
  if [[ "$value" == *SET_* ]]; then
    echo "ERROR: completa todos los valores SET_* del fichero de entorno." >&2
    exit 64
  fi
done

if [[ ! "${DOCUMENTS_BUCKET:-cmp-documents}" =~ ^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$ ]]; then
  echo "ERROR: DOCUMENTS_BUCKET no es un nombre S3 válido." >&2
  exit 64
fi
if [[ "$PLATFORM_ADMIN_EMAIL" == *@example.com ]]; then
  echo "ERROR: reemplaza PLATFORM_ADMIN_EMAIL por la cuenta de plataforma de Staging." >&2
  exit 64
fi

echo "=== 1/5 PostgreSQL + MinIO ==="
docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" up -d --wait postgres minio

echo "=== 2/6 Bucket S3 y credenciales de servicio ==="
docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" run --rm --no-deps minio-init

echo "=== 3/6 Credenciales PostgreSQL de mínimo privilegio ==="
export PGPASSWORD="$POSTGRES_ADMIN_PASSWORD"
psql -h 127.0.0.1 -p "$POSTGRES_PORT" -U "$POSTGRES_ADMIN_USER" -d "$POSTGRES_DB" \
  -v app_password="$CMP_APP_PASSWORD" \
  -c "ALTER ROLE cmp_app PASSWORD :'app_password';"
psql -h 127.0.0.1 -p "$POSTGRES_PORT" -U "$POSTGRES_ADMIN_USER" -d "$POSTGRES_DB" \
  -v worker_password="$CMP_WORKER_PASSWORD" \
  -c "ALTER ROLE cmp_worker PASSWORD :'worker_password';"
psql -h 127.0.0.1 -p "$POSTGRES_PORT" -U "$POSTGRES_ADMIN_USER" -d "$POSTGRES_DB" \
  -v migrator_password="$PGMIGRATOR_PASSWORD" \
  -c "ALTER ROLE cmp_migrator PASSWORD :'migrator_password';"
psql -h 127.0.0.1 -p "$POSTGRES_PORT" -U "$POSTGRES_ADMIN_USER" -d "$POSTGRES_DB" \
  -c "GRANT CREATE ON DATABASE \"$POSTGRES_DB\" TO cmp_migrator; CREATE SCHEMA IF NOT EXISTS cmp_migrations AUTHORIZATION cmp_migrator; ALTER SCHEMA cmp_migrations OWNER TO cmp_migrator;"
unset PGPASSWORD

echo "=== 4/6 Migraciones expand con cmp_migrator ==="
export PGHOST=127.0.0.1
export PGPORT="$POSTGRES_PORT"
export PGDATABASE="$POSTGRES_DB"
export PGMIGRATOR_USER
export PGMIGRATOR_PASSWORD
bash "$REPO_ROOT/scripts/migrate-database.sh"
unset PGMIGRATOR_PASSWORD

echo "=== 5/6 Despliegue de imágenes ==="
docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" up -d --wait api worker frontend

echo "=== 6/6 Health checks ==="
API_PORT="${API_PORT:-8081}"
BASE="http://127.0.0.1:${API_PORT}"
for _ in $(seq 1 30); do
  if curl -fsS "$BASE/health/live" >/dev/null 2>&1; then
    break
  fi
  sleep 2
done
curl -fsS "$BASE/health/live" >/dev/null
curl -fsS "$BASE/health/ready" >/dev/null
echo "Staging deployment healthy: $BASE"
FRONTEND_URL="http://127.0.0.1:${FRONTEND_PORT:-8082}"
curl -fsS "$FRONTEND_URL/" >/dev/null
echo "Staging frontend healthy: $FRONTEND_URL"

if [ "${RUN_STAGING_TESTS:-0}" = "1" ]; then
  dotnet test "$REPO_ROOT/tests/integration/Cmp.IntegrationTests/Cmp.IntegrationTests.csproj" \
    --configuration Release
fi
