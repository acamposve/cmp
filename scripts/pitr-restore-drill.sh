#!/usr/bin/env bash
# ============================================================================
# scripts/pitr-restore-drill.sh — Prueba de restauración PITR (Doc 15 §3.2,
# Doc 17 §3.3; W4-T8).
#
# Simulacro COMPLETO de desastre contra PostgreSQL 17 + MinIO en Docker.
# Verifica, sobre la base restaurada:
#
#   1. PITR: base backup + replay de WAL hasta recovery_target_time; las
#      escrituras posteriores al target NO aparecen y las previas sí.
#   2. Cadena de auditoría: verify-audit-chain (Doc 11 §4.3) en verde sobre
#      los datos restaurados (hashes encadenados reales, Doc 11 §2.3).
#   3. Crypto-Shredding (Doc 04 §2.2, ADR-0005): la clave individual
#      destruida NO reaparece tras la restauración — el almacén de secretos
#      es EXTERNO a los respaldos de BD (bucket MinIO cmp-secret-vault,
#      simulacro del Secret Manager de Doc 15 §3) — y la tumba
#      (crypto_shredded_at) sobrevive.
#
# Arquitectura del simulacro:
#   - WAL archivado a MinIO (bucket cmp-pitr-wal) con archive_command (mc).
#   - Base backup pg_basebackup ANTES del target, subido a MinIO
#     (bucket cmp-basebackup): en un desastre real el host se pierde entero,
#     así que el respaldo base también vive offsite.
#   - Escrituras pre-target (3 bloques encadenados) + shredding de la clave
#     → base backup → TARGET → escritura post-target → "desastre" (se destruye
#     el primario) → restauración en cluster nuevo con recovery_target_time.
#
# Uso: bash scripts/pitr-restore-drill.sh
# Requiere: docker, dotnet (seeder + verificador de cadena).
# ============================================================================
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK_DIR="$(mktemp -d)"
PG_PORT="${PITR_PG_PORT:-55433}"
PG="cmp-pitr-pg-$$"
PG_RESTORED="cmp-pitr-pg-restored-$$"
PG_PREPARE="cmp-pitr-pg-prepare-$$"
S3="cmp-pitr-minio-$$"
NET="cmp-pitr-net-$$"
DB_PASSWORD="cmp_local_dev"
BUCKET="cmp-pitr-wal"
BASEBACKUP_BUCKET="cmp-basebackup"
VAULT_BUCKET="cmp-secret-vault"
VICTIM_USER="0195aaaa-7b3a-7e1e-9d3a-000000000001"
FAILURES=0

cleanup() {
  docker rm -fv "$PG" "$PG_RESTORED" "$S3" "$PG_PREPARE" >/dev/null 2>&1 || true
  docker rmi -f "cmp-pitr-restored-image:$$" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
  rm -rf "$WORK_DIR"
}
trap cleanup EXIT

step() { echo ""; echo "=== $* ==="; }
pass() { echo "PASS: $*"; }
fail() { echo "FAIL: $*"; FAILURES=$((FAILURES + 1)); }

# ---------------------------------------------------------------------------
# 0. Infraestructura: MinIO + PostgreSQL 17 con archivado WAL a MinIO.
# ---------------------------------------------------------------------------
step "0/7 Arranque de MinIO y PostgreSQL 17 (archivado WAL)"
docker network create "$NET" >/dev/null
docker run -d --name "$S3" --network "$NET" -p "127.0.0.1:${PITR_S3_PORT:-59001}:9000" \
  --entrypoint sh -e MINIO_ROOT_USER=cmp_pitr -e MINIO_ROOT_PASSWORD="$DB_PASSWORD" \
  elestio/minio:latest -c 'mkdir -p /data/cmp-pitr-wal /data/cmp-basebackup /data/cmp-secret-vault && exec minio server /data' >/dev/null

docker run -d --name "$PG" --network "$NET" \
  -p "127.0.0.1:${PG_PORT}:5432" \
  -e POSTGRES_USER=cmp_admin -e POSTGRES_PASSWORD="$DB_PASSWORD" -e POSTGRES_DB=cmp \
  postgres:17-alpine >/dev/null

for _ in $(seq 1 60); do
  docker exec "$PG" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp >/dev/null 2>&1 && break
  sleep 1
done
docker exec "$PG" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp >/dev/null

# Cliente mc (MinIO Client) dentro del contenedor de Postgres: sube el WAL y
# el base backup a MinIO. El paquete apk 'mc' es Midnight Commander; el binario
# oficial se descarga de dl.min.io (URL AIStor actual; la antigua client/mc
# devuelve 410 Gone). MC_CONFIG_DIR compartido: archive_command corre como el
# usuario postgres y necesita leer la configuración del alias.
docker exec "$PG" sh -c '
  if ! command -v mc >/dev/null 2>&1 || ! mc --version 2>/dev/null | grep -qi "mc version\|RELEASE"; then
    wget -q https://dl.min.io/aistor/mc/release/linux-amd64/mc -O /usr/local/bin/mc
    chmod +x /usr/local/bin/mc
  fi
  export MC_CONFIG_DIR=/tmp/mc-config
  mc alias set pitr http://'"$S3"':9000 cmp_pitr '"$DB_PASSWORD"' >/dev/null
  for _ in $(seq 1 60); do
    mc ready pitr >/dev/null 2>&1 && break
    sleep 1
  done
  mc ready pitr >/dev/null
  chmod -R a+rX /tmp/mc-config
  mc mb pitr/'"$BUCKET"' --ignore-existing >/dev/null
  mc mb pitr/'"$BASEBACKUP_BUCKET"' --ignore-existing >/dev/null
  mc mb pitr/'"$VAULT_BUCKET"' --ignore-existing >/dev/null
'
pass "MinIO listo (WAL + base backup + almacén de secretos simulado)"

# Archivado WAL: archive_command sube cada segmento a MinIO. El comando va
# entrecomillado (la '!' sin comillas rompe el parseo de postgresql.conf) y
# usa el MC_CONFIG_DIR compartido (corre como usuario postgres).
docker exec -i "$PG" sh -c "cat >> /var/lib/postgresql/data/postgresql.conf" <<'PGCONF'
archive_mode = on
wal_level = replica
archive_timeout = 10s
archive_command = 'test -f /tmp/wal-archive/%f || cp %p /tmp/wal-archive/%f; MC_CONFIG_DIR=/tmp/mc-config mc cp /tmp/wal-archive/%f pitr/cmp-pitr-wal/ >/dev/null 2>&1'
PGCONF
docker exec "$PG" sh -c 'mkdir -p /tmp/wal-archive && chown postgres:postgres /tmp/wal-archive'
docker restart "$PG" >/dev/null
for _ in $(seq 1 30); do
  docker exec "$PG" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp >/dev/null 2>&1 && break
  sleep 1
done
docker exec "$PG" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp >/dev/null
docker exec "$PG" psql -U cmp_admin -d cmp -tA -c "SHOW archive_mode" | grep -q on \
  && pass "archive_mode=on, wal_level=replica" \
  || { fail "archive_mode no quedó activo"; exit 1; }

# ---------------------------------------------------------------------------
# 1. Esquema: roles + migraciones con cmp_migrator (igual que Staging).
# ---------------------------------------------------------------------------
step "1/7 Roles y migraciones (cmp_migrator)"
docker exec -i -e PGPASSWORD="$DB_PASSWORD" "$PG" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -v ON_ERROR_STOP=1 -q < scripts/init-db-roles.sql
cat > "$WORK_DIR/psql" <<'PSQL_WRAPPER'
#!/usr/bin/env bash
set -euo pipefail
args=()
sql_file=""
while (($#)); do
  if [ "$1" = "-f" ] && [ "$#" -ge 2 ]; then
    sql_file="$2"
    shift 2
  else
    args+=("$1")
    shift
  fi
done
if [ -n "$sql_file" ]; then
  docker exec -i -e PGPASSWORD="${PITR_DB_PASSWORD:?}" "${PITR_PG_CONTAINER:?}" \
    psql "${args[@]}" < "$sql_file"
else
  docker exec -i -e PGPASSWORD="${PITR_DB_PASSWORD:?}" "${PITR_PG_CONTAINER:?}" \
    psql "${args[@]}"
fi
PSQL_WRAPPER
chmod +x "$WORK_DIR/psql"
export PATH="$WORK_DIR:$PATH"
export PITR_PG_CONTAINER="$PG" PITR_DB_PASSWORD="$DB_PASSWORD"
export PGHOST=127.0.0.1 PGPORT=5432 PGDATABASE=cmp PGMIGRATOR_USER=cmp_migrator PGMIGRATOR_PASSWORD="$DB_PASSWORD"
bash "$REPO_ROOT/scripts/migrate-database.sh"
bash "$REPO_ROOT/scripts/migrate-database.sh"
unset PGMIGRATOR_PASSWORD PITR_DB_PASSWORD
pass "Esquema cmp_* migrado por cmp_migrator; segunda ejecución idempotente"

# ---------------------------------------------------------------------------
# 2. Datos pre-target: auditoría encadenada real + usuario con clave externa.
# ---------------------------------------------------------------------------
step "2/7 Datos pre-target (seeder con hashes reales)"
dotnet run --project "$REPO_ROOT/scripts/pitr-drill-seeder" -- \
  --connection-string "Host=127.0.0.1;Port=${PG_PORT};Database=cmp;Username=cmp_migrator;Password=$DB_PASSWORD" \
  --pre-target-entries 3 \
  --victim-user "$VICTIM_USER"

# Clave individual del usuario en el almacén EXTERNO (nunca en los respaldos).
docker exec "$PG" sh -c "export MC_CONFIG_DIR=/tmp/mc-config; printf '%s' 'clave-aes-256-del-usuario' | mc pipe pitr/$VAULT_BUCKET/cmp/identity/user-keys/$VICTIM_USER"
docker exec "$PG" sh -c \
  "export MC_CONFIG_DIR=/tmp/mc-config; mc rm pitr/$VAULT_BUCKET/cmp/identity/user-keys/$VICTIM_USER >/dev/null"
docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG" psql -h 127.0.0.1 -U cmp_admin -d cmp -q -c \
  "UPDATE cmp_identity.users SET crypto_shredded_at = now(),
     email_ciphertext = NULL, email_key_id = NULL,
     display_name_ciphertext = NULL, display_name_key_id = NULL
   WHERE id = '$VICTIM_USER';"
pass "3 bloques encadenados + clave externa destruida + tumba de shredding persistida"

# ---------------------------------------------------------------------------
# 3. Base backup ANTES del target → TARGET → escrituras post-target.
# ---------------------------------------------------------------------------
step "3/7 Base backup, target y escrituras post-target"
# Base backup + subida a MinIO en un solo exec (en el desastre se pierde el
# host entero, así que el respaldo base también vive offsite).
docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG" sh -c '
  export MC_CONFIG_DIR=/tmp/mc-config
  rm -rf /tmp/basebackup
  pg_basebackup -h 127.0.0.1 -U cmp_admin -D /tmp/basebackup -Fp -Xs >/dev/null
  mc rm --recursive --force pitr/cmp-basebackup/ >/dev/null 2>&1 || true
  mc mirror /tmp/basebackup pitr/cmp-basebackup >/dev/null
  echo "objetos=$(mc ls pitr/cmp-basebackup | wc -l)"
'

TARGET_TIME=$(docker exec "$PG" psql -U cmp_admin -d cmp -tA -c \
  "SELECT to_char(clock_timestamp() AT TIME ZONE 'utc', 'YYYY-MM-DD HH24:MI:SS.MS+00')")
echo "Target time (UTC): $TARGET_TIME"

sleep 2
# Escritura POST-target: NO debe sobrevivir al PITR.
docker exec -i -e PGPASSWORD="$DB_PASSWORD" "$PG" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -v ON_ERROR_STOP=1 -q <<'SQL'
INSERT INTO cmp_audit.audit_entries
  (id, sequence_number, occurred_at, category, actor_type, actor_id, company_id,
   operation, entity, entity_id, before_state, after_state, origin_ip,
   origin_user_agent, origin_host, correlation_id, previous_hash, entry_hash)
VALUES
  ('0195bbbb-0000-7e1e-9d3a-0000000000ff', 99, now(),
   'System', 'System', '00000000-0000-0000-0000-000000000000', NULL,
   'Drill.PostTarget', 'drill', '0195bbbb-0000-7e1e-9d3a-000000000099',
   NULL, '{"note":"post-target"}', '127.0.0.1', 'pitr-drill', 'pitr-drill', NULL,
   '0000000000000000000000000000000000000000000000000000000000000000',
   '0000000000000000000000000000000000000000000000000000000000000000');
SQL

pass "Escritura post-target creada (no debe sobrevivir a la restauración)"

# Forzar archivado del WAL con las escrituras post-target y la tumba.
docker exec "$PG" psql -U cmp_admin -d cmp -tA -c "SELECT pg_switch_wal();" >/dev/null
sleep 8
echo "Segmentos WAL en MinIO: $(docker exec "$PG" sh -c "export MC_CONFIG_DIR=/tmp/mc-config; mc ls pitr/$BUCKET | wc -l")"

# ---------------------------------------------------------------------------
# 4. DESASTRE: destrucción del primario y restauración PITR.
# ---------------------------------------------------------------------------
step "4/7 Desastre y restauración PITR (target = $TARGET_TIME)"
# El WAL y el base backup en MinIO sobreviven al desastre (offsite).
docker stop "$PG" >/dev/null
docker rm -v "$PG" >/dev/null

# Base backup desde MinIO + restore_command desde MinIO + recovery_target_time.
# Se prepara el directorio de datos en un contenedor auxiliar (entrypoint sleep)
# y se consolida en una imagen: docker exec no funciona sobre contenedor parado.
docker rm -f "$PG_PREPARE" >/dev/null 2>&1 || true
docker run -d --name "$PG_PREPARE" --network "$NET" \
  --entrypoint sh postgres:17-alpine -c 'sleep 600' >/dev/null

docker exec -e TARGET_TIME="$TARGET_TIME" "$PG_PREPARE" sh -c '
  set -eu
  # Fuera del VOLUME declarado de la imagen: docker commit NO incluye el
  # contenido de volúmenes, así que el cluster restaurado se prepara en
  # /prep/data y el contenedor final arranca con PGDATA=/prep/data.
  mkdir -p /prep/data
  wget -q https://dl.min.io/aistor/mc/release/linux-amd64/mc -O /usr/local/bin/mc
  chmod +x /usr/local/bin/mc
  export MC_CONFIG_DIR=/tmp/mc-config
  mc alias set pitr http://'"$S3"':9000 cmp_pitr '"$DB_PASSWORD"' >/dev/null
  chmod -R a+rX /tmp/mc-config
  mc mirror pitr/cmp-basebackup/ /prep/data/ >/dev/null
  chown -R postgres:postgres /prep/data
  chmod 700 /prep/data
  # Directorios vacíos que pg_basebackup no incluye (requisito estándar de
  # restauración: pg_notify, pg_replslot, pg_tblspc, etc.).
  mkdir -p /prep/data/pg_notify /prep/data/pg_replslot /prep/data/pg_tblspc \
           /prep/data/pg_subtrans /prep/data/pg_xact \
           /prep/data/pg_multixact/members /prep/data/pg_multixact/offsets \
           /prep/data/pg_logical/mappings /prep/data/pg_logical/snapshots \
           /prep/data/pg_twophase /prep/data/pg_commit_ts /prep/data/pg_snapshots \
           /prep/data/pg_stat /prep/data/pg_stat_tmp /prep/data/pg_wal/archive_status
  # Seed SLRU segment zero files that pg_basebackup omits when still empty.
  mkdir -p /tmp/reference
  chown postgres:postgres /tmp/reference
  gosu postgres initdb -D /tmp/reference --no-sync --auth=trust >/dev/null
  for slru in pg_subtrans/0000 pg_xact/0000 pg_multixact/offsets/0000 pg_multixact/members/0000; do
    if [ ! -e "/prep/data/$slru" ]; then
      cp "/tmp/reference/$slru" "/prep/data/$slru"
      chown postgres:postgres "/prep/data/$slru"
    fi
  done
  rm -rf /tmp/reference
  chown -R postgres:postgres /prep/data
  touch /prep/data/recovery.signal
  echo "preparación OK: $(ls /prep/data | wc -l) entradas"
'
docker exec -i "$PG_PREPARE" sh -c "cat >> /prep/data/postgresql.conf" <<EOF
restore_command = 'MC_CONFIG_DIR=/tmp/mc-config mc cp pitr/cmp-pitr-wal/%f /prep/data/pg_wal/%f 2>/dev/null'
recovery_target_time = '${TARGET_TIME}'
recovery_target_action = promote
EOF
# --change fija PGDATA en la imagen: evita el -e PGDATA=... por CLI, que Git
# Bash (MSYS) reescribe como ruta de Windows y rompe el arranque.
docker commit --change 'ENV PGDATA=/prep/data' "$PG_PREPARE" cmp-pitr-restored-image:$$ >/dev/null

docker run -d --name "$PG_RESTORED" --network "$NET" \
  -p "127.0.0.1:${PG_PORT}:5432" \
  -e POSTGRES_USER=cmp_admin -e POSTGRES_PASSWORD="$DB_PASSWORD" -e POSTGRES_DB=cmp \
  --entrypoint docker-entrypoint.sh \
  cmp-pitr-restored-image:$$ postgres >/dev/null
  RESTORE_READY=0
for _ in $(seq 1 90); do
    if docker exec "$PG_RESTORED" pg_isready -h 127.0.0.1 -U cmp_admin -d cmp >/dev/null 2>&1; then
      RESTORE_READY=1
      break
    fi
    if ! docker inspect --format '{{.State.Running}}' "$PG_RESTORED" 2>/dev/null | grep -q true; then
      docker logs "$PG_RESTORED" >&2
      fail "El contenedor restaurado terminó durante el arranque."
      exit 1
    fi
  sleep 1
done
  if [ "$RESTORE_READY" -ne 1 ]; then
    docker logs "$PG_RESTORED" >&2
    fail "PostgreSQL restaurado no quedó listo dentro del plazo."
    exit 1
  fi
IN_RECOVERY=$(docker exec "$PG_RESTORED" psql -U cmp_admin -d cmp -tA -c "SELECT pg_is_in_recovery()")
[ "$IN_RECOVERY" = "f" ] && pass "Cluster restaurado y promovido" \
  || { fail "El cluster sigue en recuperación (pg_is_in_recovery=$IN_RECOVERY)"; exit 1; }

# ---------------------------------------------------------------------------
# 5. Verificación 1: PITR cortó exactamente en el target.
# ---------------------------------------------------------------------------
step "5/7 Verificación PITR"
POST_TARGET=$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG_RESTORED" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -tA -c \
  "SELECT count(*) FROM cmp_audit.audit_entries WHERE operation = 'Drill.PostTarget'")
[ "$POST_TARGET" = "0" ] \
  && pass "Escrituras post-target ausentes (0 filas Drill.PostTarget)" \
  || fail "Aparecen $POST_TARGET filas post-target: el PITR no cortó en el target"

PRE_TARGET=$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG_RESTORED" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -tA -c \
  "SELECT count(*) FROM cmp_audit.audit_entries WHERE operation = 'Drill.PreRestore'")
[ "$PRE_TARGET" -ge 3 ] \
  && pass "Escrituras pre-target sobreviven ($PRE_TARGET bloques)" \
  || fail "Faltan bloques pre-target ($PRE_TARGET < 3)"

# ---------------------------------------------------------------------------
# 6. Verificación 2: cadena de auditoría íntegra (verify-audit-chain).
# ---------------------------------------------------------------------------
step "6/7 Verificación de cadena de auditoría (verify-audit-chain)"
if dotnet run --project "$REPO_ROOT/scripts/audit-chain-verifier" -- \
     --connection-string "Host=127.0.0.1;Port=${PG_PORT};Database=cmp;Username=cmp_admin;Password=$DB_PASSWORD" \
     --fail-on-gap; then
  pass "Cadena de auditoría ÍNTEGRA tras la restauración"
else
  fail "Cadena de auditoría ROTA tras la restauración"
fi

# ---------------------------------------------------------------------------
# 7. Verificación 3: irrecuperabilidad del Crypto-Shredding.
# ---------------------------------------------------------------------------
step "7/7 Verificación Crypto-Shredding post-restauración"

TOMB=$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG_RESTORED" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -tA -c \
  "SELECT count(*) FROM cmp_identity.users WHERE id = '$VICTIM_USER' AND crypto_shredded_at IS NOT NULL")
[ "$TOMB" = "1" ] \
  && pass "Tumba crypto_shredded_at sobrevive a la restauración" \
  || fail "La tumba del usuario no sobrevivió al PITR"

if docker exec "$PG_PREPARE" sh -c \
     "export MC_CONFIG_DIR=/tmp/mc-config; mc stat pitr/$VAULT_BUCKET/cmp/identity/user-keys/$VICTIM_USER >/dev/null 2>&1"; then
  fail "La clave destruida REAPARECIÓ en el almacén: irrecuperabilidad ROTA"
else
  pass "La clave destruida sigue ausente del almacén externo (irrecuperable)"
fi

CIPHER=$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$PG_RESTORED" \
  psql -h 127.0.0.1 -U cmp_admin -d cmp -tA -c \
  "SELECT count(*) FROM cmp_identity.users WHERE id = '$VICTIM_USER'
     AND email_ciphertext IS NULL AND email_key_id IS NULL")
[ "$CIPHER" = "1" ] \
  && pass "Columnas cifradas siguen purgadas (email_ciphertext/email_key_id NULL)" \
  || fail "Las columnas cifradas reaparecieron tras la restauración"

# ---------------------------------------------------------------------------
# Resultado
# ---------------------------------------------------------------------------
step "Resultado del simulacro PITR"
if [ "$FAILURES" -eq 0 ]; then
  echo "PITR-DRILL: GREEN — PITR, cadena de auditoría y Crypto-Shredding verificados."
  exit 0
else
  echo "PITR-DRILL: $FAILURES fallo(s) — revisar la salida anterior."
  exit 1
fi
