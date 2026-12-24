#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
: "${STAGING_HOST:?Falta STAGING_HOST}" \
  "${STAGING_USER:?Falta STAGING_USER}" \
  "${STAGING_REMOTE_PATH:?Falta STAGING_REMOTE_PATH}" \
  "${STAGING_SSH_KEY:?Falta STAGING_SSH_KEY}" \
  "${STAGING_KNOWN_HOSTS:?Falta STAGING_KNOWN_HOSTS}" \
  "${STAGING_RELEASE_ID:?Falta STAGING_RELEASE_ID}" \
  "${STAGING_IMAGES_ARCHIVE:?Falta STAGING_IMAGES_ARCHIVE}"

if [[ ! "$STAGING_HOST" =~ ^[A-Za-z0-9.-]+$ ||
      ! "$STAGING_USER" =~ ^[A-Za-z0-9._-]+$ ||
      ! "$STAGING_REMOTE_PATH" =~ ^/[A-Za-z0-9._/-]+$ ||
      "$STAGING_REMOTE_PATH" == "/" ||
      "$STAGING_REMOTE_PATH" == *"/../"* ||
      "$STAGING_REMOTE_PATH" == */.. ||
      ! "$STAGING_RELEASE_ID" =~ ^[0-9a-f]{40,64}$ ]]; then
  echo "ERROR: host, user, remote path, or release id has an invalid format." >&2
  exit 64
fi

if [ ! -f "$STAGING_IMAGES_ARCHIVE" ]; then
  echo "ERROR: no existe STAGING_IMAGES_ARCHIVE." >&2
  exit 66
fi

TMP_DIR="$(mktemp -d)"
cleanup() {
  rm -rf "$TMP_DIR"
}
trap cleanup EXIT

SSH_KEY="$TMP_DIR/staging_key"
KNOWN_HOSTS="$TMP_DIR/known_hosts"
PACKAGE="$TMP_DIR/staging-release.tar.gz"
IMAGE_ARCHIVE="$TMP_DIR/staging-images.tar"
printf '%s\n' "$STAGING_SSH_KEY" > "$SSH_KEY"
printf '%s\n' "$STAGING_KNOWN_HOSTS" > "$KNOWN_HOSTS"
chmod 600 "$SSH_KEY" "$KNOWN_HOSTS"
cp "$STAGING_IMAGES_ARCHIVE" "$IMAGE_ARCHIVE"

FILE_LIST="$TMP_DIR/files.txt"
printf '%s\n' \
  deploy/staging/docker-compose.staging.yml \
  deploy/staging/deploy-staging.sh \
  deploy/staging/init-object-storage.sh \
  scripts/migrate-database.sh \
  scripts/init-db-roles.sql > "$FILE_LIST"
(
  cd "$REPO_ROOT"
  find src/modules -type f -path '*/Migrations/*.sql' -print
) >> "$FILE_LIST"
tar -czf "$PACKAGE" -C "$REPO_ROOT" -T "$FILE_LIST"

SSH_OPTIONS=(-i "$SSH_KEY" -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes -o "UserKnownHostsFile=$KNOWN_HOSTS")
REMOTE="$STAGING_USER@$STAGING_HOST"
REMOTE_RELEASE="$STAGING_REMOTE_PATH/releases/$STAGING_RELEASE_ID"

ssh "${SSH_OPTIONS[@]}" "$REMOTE" "mkdir -p '$REMOTE_RELEASE'"
scp "${SSH_OPTIONS[@]}" "$PACKAGE" "$IMAGE_ARCHIVE" "$REMOTE:$REMOTE_RELEASE/"
ssh "${SSH_OPTIONS[@]}" "$REMOTE" \
  "cd '$REMOTE_RELEASE' && tar -xzf staging-release.tar.gz && docker load -i staging-images.tar && STAGING_ENV_FILE='$STAGING_REMOTE_PATH/.env' API_IMAGE='cmp-api:$STAGING_RELEASE_ID' WORKER_IMAGE='cmp-worker:$STAGING_RELEASE_ID' FRONTEND_IMAGE='cmp-frontend:$STAGING_RELEASE_ID' bash deploy/staging/deploy-staging.sh"
