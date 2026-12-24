# CMP — Runbook de Go-Live

**Tarea:** W4-T8 — validación en Staging, restauración PITR y Go-Live
**Estado:** drill PITR local GREEN (24/12/2026); Staging real y Go-Live siguen bloqueados por decisiones y secretos externos.
**Última actualización:** 24/12/2026

## 1. Estado y política de despliegue

- Los Dockerfiles de API, Worker y frontend son multi-etapa y ejecutan el runtime con UID no-root.
- CI construye las tres imágenes y Trivy bloquea hallazgos HIGH/CRITICAL. La promoción no utiliza imágenes distintas a las validadas por SHA.
- Escaneo local de las imágenes reconstruidas con Trivy 0.77.0 (24/12/2026): API 26 MEDIUM, Worker 26 MEDIUM y frontend 0; las tres tienen 0 HIGH y 0 CRITICAL. Los hallazgos MEDIUM siguen registrados y no se consideran una imagen sin vulnerabilidades.
- El despliegue SSH a Staging solo se ejecuta cuando `STAGING_ENABLED=true` **y** `STAGING_DEPLOY_METHOD=ssh`; necesita un environment de GitHub `staging` configurado.
- Production permanece desactivado salvo que `PRODUCTION_ENABLED=true`, Staging haya terminado en verde y el environment `production` exija aprobación humana. No habilitar esa variable antes de cumplir la lista de §6. No existe permiso para auto-promover a Production.
- Docker Compose de `deploy/staging/` sirve como entorno de validación de un solo host, no implementa por sí solo la topología multi-AZ de Producción.

## 2. Decisiones de hosting pendientes

Registrar proveedor, región, cuenta, propietario operativo y procedimiento de recuperación antes de habilitar `STAGING_ENABLED`:

| Componente | Requisito de elección |
|---|---|
| Cómputo/contenedores | Host Linux administrado con Docker Compose o plataforma de contenedores; TLS/WAF en el borde, health checks, actualizaciones de seguridad, registros centralizados y rollback. Para Producción: múltiples zonas e instancias API/Worker sin estado. |
| PostgreSQL | PostgreSQL 17 administrado, red privada, TLS, HA/failover, WAL archiving/PITR fuera del host y credenciales separadas para admin, `cmp_migrator`, `cmp_app` y `cmp_worker`. Definir y probar RPO ≤ 5 min / RTO ≤ 30 min. |
| Object Storage | Proveedor S3-compatible con TLS, cifrado, versionado y redundancia. Crear credenciales de servicio con acceso solo al bucket de documentos; no usar la cuenta root de MinIO. |
| Secret Manager | Proveedor gestionado que almacene pepper de Identity, claves de firma JWT, credenciales de DB y S3, credenciales del correo y claves de cifrado por usuario. El almacén de claves individuales debe ser independiente de los backups de PostgreSQL para conservar la irrecuperabilidad tras PITR. |
| Correo | Elegir y configurar un proveedor SMTP/API transaccional, dominios SPF/DKIM/DMARC, rebotes y alertas. Sustituir `LogEmailDeliveryPort` y el mecanismo de códigos de correo antes de enviar notificaciones reales. |
| Operación | Definir DNS, certificados/renovación TLS, alertas, retención de logs, guardias, permisos del equipo y runbook de rollback/incidentes. |

Los adaptadores actuales `InMemorySecretVault`, `InMemoryMfaChallengeStore`, `InMemoryPendingMfaEnrollmentStore` y `LogEmailDeliveryPort` son implementaciones locales, no servicios de Producción. El pepper por variable de entorno es solo un puente temporal y no equivale a integrar un Secret Manager.

## 3. Variables y secretos requeridos

### GitHub

En variables del repositorio y environment `staging`:

- `STAGING_ENABLED=true` y `STAGING_DEPLOY_METHOD=ssh`, únicamente después de provisionar el host.
- `STAGING_REMOTE_PATH`: directorio absoluto persistente y escribible por el usuario de despliegue.
- Secrets `STAGING_HOST`, `STAGING_USER`, `STAGING_SSH_KEY` y `STAGING_KNOWN_HOSTS`. El último debe contener la clave pública del host verificada fuera de banda; el workflow no confía en un `ssh-keyscan` no autenticado.
- Mantener `PRODUCTION_ENABLED` sin configurar. Solo establecerlo tras cerrar §6 y confirmar revisores obligatorios en el environment protegido `production`.
- El host debe tener Docker Engine/Compose, `psql` cliente, `curl`, red privada y permisos limitados para el usuario de despliegue.

### `deploy/staging/.env` del host

Copiar `.env.staging.example` a `$STAGING_REMOTE_PATH/.env`, restringir permisos al operador y cambiar todos los valores `SET_*`:

- Imágenes `API_IMAGE`, `WORKER_IMAGE`, `FRONTEND_IMAGE` (el workflow las sobrescribe por el SHA validado).
- DB: `POSTGRES_IMAGE`, `POSTGRES_ADMIN_USER`, `POSTGRES_ADMIN_PASSWORD`, `POSTGRES_DB`, `POSTGRES_PORT`, `CMP_APP_PASSWORD`, `CMP_WORKER_PASSWORD`, `PGMIGRATOR_USER=cmp_migrator`, `PGMIGRATOR_PASSWORD`.
- S3/MinIO: `MINIO_IMAGE`, `MINIO_CLIENT_IMAGE`, `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD`, `MINIO_PORT`, `MINIO_CONSOLE_PORT`, `DOCUMENTS_BUCKET`, `DOCUMENTS_STORAGE_SERVICE_URL`, `DOCUMENTS_STORAGE_ACCESS_KEY`, `DOCUMENTS_STORAGE_SECRET_KEY`. Compose crea un bucket y un usuario/policy limitados para el MinIO local de Staging; para proveedores S3 externos, crear el principal equivalente fuera de banda. No copiar las credenciales root a la aplicación.
- API/UI: `API_PORT`, `FRONTEND_PORT`, `IDENTITY_PEPPER` (aleatorio, ≥32 bytes y procedente del Secret Manager), `PLATFORM_ADMIN_EMAIL`.

No usar valores de ejemplo ni secretos reutilizados de Development. El archivo `.env` real jamás se versiona. En Producción los secretos deben llegar desde el Secret Manager/plataforma de hosting, no desde un archivo plano.

El script de despliegue carga `.env` como un archivo de asignaciones shell confiable del operador. Usar valores base64/sin metacaracteres o comillas shell correctas; nunca incluir comandos, sustituciones o código en ese archivo.

## 4. Despliegue y migraciones

1. Provisionar Staging con datos sintéticos, PostgreSQL 17, Object Storage y credenciales aisladas de cualquier entorno productivo.
2. Instalar herramientas host requeridas y verificar el archivo `.env`.
3. Ejecutar `bash deploy/staging/deploy-staging.sh` para un despliegue manual controlado. El script inicia PostgreSQL/MinIO, rota las contraseñas de roles, aplica EXPAND con `cmp_migrator`, levanta las imágenes y prueba `/health/live` y `/health/ready`.
4. El workflow de CD empaqueta migraciones e imágenes validadas, las transfiere por SSH con `known_hosts` fijado y ejecuta el mismo script. Solo se habilita con las dos variables de Staging y secretos completos.
5. Ejecutar integración y Playwright en Staging y registrar SHA, resultado, migraciones y aprobación en el PR/release.
6. CONTRACT es una acción posterior explícita: verificar que ninguna instancia/código desplegado usa la estructura antigua y coordinar ventana/rollback antes de `CONTRACT_APPROVED=true bash scripts/migrate-database.sh --contract`. Nunca ejecutar contract en el mismo release que EXPAND.

## 5. PITR y verificación de integridad

Ejecutar desde la raíz del repositorio con Docker y .NET SDK 10 disponibles:

```bash
bash scripts/pitr-restore-drill.sh
```

El drill usa PostgreSQL 17 y MinIO efímeros, crea una cadena de auditoría con el verificador real, destruye una clave sintética antes del backup base, establece un punto objetivo, introduce una escritura posterior, elimina el primario y restaura el cluster. El resultado solo es GREEN cuando se comprueba que:

- El cluster restaurado sale de recovery; las entradas anteriores existen y la escritura posterior no existe.
- `scripts/audit-chain-verifier` verifica la cadena restaurada desde el génesis (`--fail-on-gap`).
- La tumba y los ciphertexts purgados sobreviven al target, y la clave individual sigue ausente del almacén externo.
- El drill limpia contenedores, red e imagen temporal al terminar.

**Última ejecución local (24/12/2026): GREEN.** Aplicó 18 migraciones EXPAND y confirmó idempotencia en la segunda ejecución; restauró 3 entradas pre-target, excluyó la escritura post-target, verificó la cadena de auditoría y confirmó que la clave destruida y los ciphertexts no reaparecieron.

El resultado sintético no sustituye el primer restore desde backups reales del proveedor, la revisión de permisos/retención ni la medición del RPO/RTO en el entorno elegido. Repetir el drill después de cambios de PostgreSQL, cifrado, almacenamiento o backup.

## 6. Bloqueos obligatorios antes de Production

Mantener `PRODUCTION_ENABLED` sin configurar hasta cerrar y documentar todos los puntos siguientes:

1. Seleccionar hosting y proveedores de Producción; provisionar HA, TLS/WAF, observabilidad, backups off-host, PITR, Secret Manager y Object Storage; cargar secretos reales y configurar revisores obligatorios del environment `production`.
2. Reemplazar `InMemorySecretVault` por el proveedor externo de secretos y validar destrucción/retención de claves individuales con el proceso real.
3. Persistir las cuentas de plataforma `CMP Admin` en un directorio respaldado por DB/proveedor de identidad con provisioning, baja y auditoría; no depender solo de `Identity:PlatformAdministrators` por configuración.
4. Mover desafíos MFA y semillas TOTP pendientes a un almacén compartido/atómico para múltiples instancias; mantener TTL, consumo único y protección contra replay.
5. Implementar la migración *expand* y el flujo de escritura/lectura que persisten `InvoiceSummary.documentId` en la relación real entre factura y documento.
6. Asignar y verificar el rol invitado al aceptar la invitación; conservar el comportamiento fail-closed mientras no exista asignación.
7. Implementar permisos acotados de `CMP Admin Operational` y `Privacy Administrator`; hoy no deben heredar el bypass de `CMP Admin Full`.
8. Reemplazar `LogEmailDeliveryPort` y los códigos de correo por un proveedor transaccional externo; probar envío, reintentos, rebotes y no filtración de PII.
9. Completar Staging real: smoke, integración, E2E, RLS, verificación de auditoría, restore PITR, rollback, revisión de seguridad y aprobación humana.
10. Registrar propietario operativo, procedimiento de incidentes, métricas/alertas y evidencia de revisión/aprobación previa al primer tráfico real.

Hasta cerrar estos bloqueos, W4-T8 queda **parcial/en progreso**: los artefactos de despliegue y el drill local son preparativos; no equivalen a aprobación de Go-Live.
