#!/bin/sh
set -eu

: "${MINIO_ROOT_USER:?Falta MINIO_ROOT_USER}" \
  "${MINIO_ROOT_PASSWORD:?Falta MINIO_ROOT_PASSWORD}" \
  "${DOCUMENTS_BUCKET:?Falta DOCUMENTS_BUCKET}" \
  "${DOCUMENTS_STORAGE_ACCESS_KEY:?Falta DOCUMENTS_STORAGE_ACCESS_KEY}" \
  "${DOCUMENTS_STORAGE_SECRET_KEY:?Falta DOCUMENTS_STORAGE_SECRET_KEY}"

bucket_length=${#DOCUMENTS_BUCKET}
case "$DOCUMENTS_BUCKET" in
  *[!a-z0-9.-]*|.*|*.|*..*|-*|*-)
    echo "ERROR: DOCUMENTS_BUCKET no es un nombre S3 válido." >&2
    exit 64
    ;;
esac
if [ "$bucket_length" -lt 3 ] || [ "$bucket_length" -gt 63 ]; then
  echo "ERROR: DOCUMENTS_BUCKET debe tener entre 3 y 63 caracteres." >&2
  exit 64
fi

mc alias set staging http://minio:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" >/dev/null
ready=0
for _ in $(seq 1 60); do
  if mc ready staging >/dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 1
done
if [ "$ready" -ne 1 ]; then
  echo "ERROR: MinIO no está listo después de 60 segundos." >&2
  exit 1
fi

mc mb --ignore-existing "staging/$DOCUMENTS_BUCKET" >/dev/null

cat > /tmp/cmp-documents-policy.json <<EOF
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": ["s3:GetBucketLocation", "s3:ListBucket"],
      "Resource": ["arn:aws:s3:::$DOCUMENTS_BUCKET"]
    },
    {
      "Effect": "Allow",
      "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
      "Resource": ["arn:aws:s3:::$DOCUMENTS_BUCKET/*"]
    }
  ]
}
EOF

if ! mc admin policy info staging cmp-documents-access >/dev/null 2>&1; then
  mc admin policy create staging cmp-documents-access /tmp/cmp-documents-policy.json >/dev/null
fi
if ! mc admin user info staging "$DOCUMENTS_STORAGE_ACCESS_KEY" >/dev/null 2>&1; then
  mc admin user add staging "$DOCUMENTS_STORAGE_ACCESS_KEY" "$DOCUMENTS_STORAGE_SECRET_KEY" >/dev/null
fi
mc admin policy attach staging cmp-documents-access --user "$DOCUMENTS_STORAGE_ACCESS_KEY" >/dev/null
