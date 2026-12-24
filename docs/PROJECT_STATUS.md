# CMP — Estado del Proyecto (Auditoría SDD)

**Base normativa:** `constitution.md` v0.2.1 · **Metodología:** Specification-Driven Development (`constitution.md` §21.4, §26)
**Fecha de auditoría:** 24/12/2026 · **Rama:** `feat/W4-T8-staging-pitr-golive`
**Complemento de:** `docs/implementation/01-implementation-tracker.md` (tracker operativo por tareas)

---

## 1. Resumen Ejecutivo

| Dimensión | Peso | Avance | Ponderado |
| :--- | :---: | :---: | :---: |
| Decisiones pendientes §25 resueltas (ADRs + especificaciones) | 20 % | 55 % | 11,0 % |
| Especificaciones, contratos y criterios de aceptación (§26, pasos 1–17) | 30 % | 90 % | 27,0 % |
| Implementación backend, worker, DB/RLS y frontend (§3, §3.4) | 35 % | 45 % | 15,8 % |
| Pruebas automatizadas (≥ 80 % Dominio/Aplicación) y CI/CD (§20–22) | 15 % | 70 % | 10,5 % |
| **TOTAL PONDERADO** | **100 %** | — | **≈ 64 %** |

> Nota: el tracker operativo (`docs/implementation/01-implementation-tracker.md`) reporta 74 % (25/34 tareas). Esta auditoría usa una ponderación por dimensiones que valora el diseño aprobado (16/17 documentos de arquitectura aprobados) por encima del conteo lineal de tareas, por lo que el resultado difiere.

---

## 2. Decisiones Pendientes §25 — Estado de Resolución (peso 20 %)

### 2.1. Resueltas (con evidencia)

| Decisión §25 | Resolución | Evidencia |
| :--- | :--- | :--- |
| §25.1 Estructura de módulos y dependencias | ADR-0001 + Doc 01 aprobado | `docs/adr/0001-modular-monolith-architecture.md`, `docs/architecture/01-general-architecture-and-monorepo.md` |
| §25.1 Aislamiento / RLS | ADR-0002 + Doc 03 aprobado | `docs/adr/0002-postgresql-rls-multi-tenancy.md`, `docs/architecture/03-companies-and-isolation.md` |
| §25.2 Identidad global, tokens contextuales | ADR-0003 + Doc 04 aprobado | `docs/adr/0003-global-identity-contextual-tokens.md`, `docs/architecture/04-identity-and-authentication.md` |
| §25.4 Outbox y Worker | ADR-0004 + Doc 10 aprobado | `docs/adr/0004-transactional-outbox-and-worker.md`, `docs/architecture/10-events-and-synchronization.md` |
| §25.5 Crypto-Shredding / anonimización por referencia | ADR-0005 + Doc 13 aprobado | `docs/adr/0005-crypto-shredding-audit-immutability.md`, `docs/architecture/13-privacy-and-data-protection.md` |
| §25.3 Modelo exacto de Signed License Lease (72 h) | ADR-0008 + Doc 07 aprobado | `docs/adr/0008-signed-license-leases-offline-tolerance.md`, `docs/architecture/07-subscriptions-and-licenses.md` |
| §25.3 Exclusión de datos monetarios/fiscales | ADR-0007 + Doc 08 aprobado | `docs/adr/0007-exclusion-of-monetary-fiscal-data.md`, `docs/architecture/08-billing-and-delinquency.md` |
| §25.1/§25.2 UUID v7 y UTC estricto | ADR-0009 | `docs/adr/0009-uuid-v7-and-strict-utc.md` |
| §25.1 Almacenamiento documental (S3, sin BYTEA) | ADR-0006 + Doc 12 aprobado | `docs/adr/0006-s3-object-storage-no-bytea.md`, `docs/architecture/12-document-management.md` |

### 2.2. Aún abiertas (requieren decisión del propietario)

| Categoría §25 | Decisiones abiertas |
| :--- | :--- |
| §25.1 Persistencia y operación | Esquema relacional completo consolidado; estrategia de migraciones formal; índices y restricciones globales; estrategia de conexiones PostgreSQL; implementación concreta de alta disponibilidad; tecnología de balanceador y WAF; proveedor de respaldos externo; tecnología del gestor centralizado de secretos |
| §25.2 Identidad y seguridad | Duración de refresh tokens; política exacta de expiración de sesiones; duración de códigos MFA; política de recuperación break-glass; estrategia de rotación de claves JWT; política de revocación anticipada de tokens |
| §25.3 Licencias | Frecuencia de renovación/sincronización operativa; parámetros finales de períodos de gracia (configurables por defecto ya definidos en Doc 07) |
| §25.4 Eventos | Política de reintentos exacta; timeout de webhooks; condiciones de ACK; política de Dead Letter definitiva; frecuencia de sincronización periódica; política de retiro de versiones |
| §25.5 Privacidad | Plazos por categoría documental; bases jurídicas por jurisdicción; procedimientos de anonimización/eliminación física; plazos SLA de solicitudes; tratamiento en respaldos |
| §25.6 Operación | Objetivos de disponibilidad (SLO); RPO/RTO; frecuencia y retención de respaldos; umbrales de alertas; cuotas iniciales; umbrales de rate limiting; política de respuesta automática ante amenazas |

**Avance §25: 55 %** — las decisiones estructurales y de seguridad de diseño están cerradas vía ADRs 0001–0009 y Docs 01–16; los parámetros operativos (§25.6 completo, parte de §25.2/§25.4/§25.5) siguen abiertos.

---

## 3. Especificaciones Detalladas §26, Pasos 1–17 (peso 30 %)

| Paso §26 | Documento | Estado | Contratos | Evidencia |
| :---: | :--- | :---: | :--- | :--- |
| 1 | Arquitectura general y monorepo | ✅ Aprobado | OpenAPI raíz, envelope v1 | `docs/architecture/01-general-architecture-and-monorepo.md`, `contracts/openapi/v1/cmp-api.v1.yaml`, `contracts/events/v1/envelope.v1.json` |
| 2 | Modelo de datos y relaciones | ✅ Aprobado | — | `docs/architecture/02-data-model-and-relationships.md` |
| 3 | Companies y aislamiento | ✅ Aprobado | `/api/v1/companies*` | `docs/architecture/03-companies-and-isolation.md` |
| 4 | Identity y autenticación | ✅ Aprobado | `/api/v1/auth/*`, `/invitations/*`, `/sessions/*`, JWKS | `docs/architecture/04-identity-and-authentication.md` |
| 5 | Roles y autorización | ✅ Aprobado | `/api/v1/roles*`, `/memberships/*` | `docs/architecture/05-roles-and-authorization.md` |
| 6 | Productos y módulos | ✅ Aprobado | `/api/v1/products*`, `/modules*`, `/capabilities*` | `docs/architecture/06-products-and-modules.md` |
| 7 | Suscripciones y licencias | ✅ Aprobado | `/api/v1/subscriptions*`, `/licenses*` | `docs/architecture/07-subscriptions-and-licenses.md` |
| 8 | Facturas y mora | ✅ Aprobado | Pendiente de publicar endpoints | `docs/architecture/08-billing-and-delinquency.md` |
| 9 | API e integraciones | ✅ Aprobado | Parcial (M2M pendiente) | `docs/architecture/09-api-and-integrations.md` |
| 10 | Eventos y sincronización | ✅ Aprobado | 11 JSON Schemas v1 + `/sync/digest` | `docs/architecture/10-events-and-synchronization.md`, `contracts/events/v1/` |
| 11 | Auditoría | ✅ Aprobado | `/api/v1/audit/*` | `docs/architecture/11-audit-and-logging.md` |
| 12 | Documentos | ✅ Aprobado | `/api/v1/documents*` | `docs/architecture/12-document-management.md` |
| 13 | Privacidad | ✅ Aprobado | Pendiente de publicar endpoints | `docs/architecture/13-privacy-and-data-protection.md` |
| 14 | Seguridad e incidentes | ✅ Aprobado | Pendiente de publicar endpoints | `docs/architecture/14-security-and-incidents.md` |
| 15 | Operación e infraestructura | ✅ Aprobado | N/A (operacional) | `docs/architecture/15-operations-and-infrastructure.md` |
| 16 | Frontend administrativo | ✅ Aprobado | Cliente TS generado | `docs/architecture/16-administrative-frontend.md`, `src/frontend/src/shared/api/schema.d.ts` |
| 17 | Estrategia de pruebas y despliegue | ⚠️ **Propuesta — pendiente de aprobación** | N/A | `docs/architecture/17-testing-and-deployment-strategy.md` |

**Avance §26: 90 %** (16/17 documentos aprobados; el 17 está en propuesta y bloquea formalmente el cierre de la fase de diseño).

---

## 4. Implementación (peso 35 %)

### 4.1. Módulos con implementación real (código + migración + endpoints + pruebas)

| Módulo | Evidencia | Pruebas unitarias | Migración SQL | RLS |
| :--- | :--- | :---: | :---: | :---: |
| Companies | `src/modules/Companies/` | 38 | ✅ | ✅ |
| Identity | `src/modules/Identity/` | 91 | ✅ | ✅ |
| Authorization | `src/modules/Authorization/` | 57 | ✅ | ✅ |
| Audit | `src/modules/Audit/` | 17 | ✅ | ✅ |
| Events (Outbox + Webhooks) | `src/modules/Events/` | 45 | ✅ | n/a |
| Documents (S3/MinIO + PDF) | `src/modules/Documents/` | 41 | ✅ | ✅ |
| Products | `src/modules/Products/` | 35 | ✅ | ✅ |
| Modules | `src/modules/Modules/` | 22 | ✅ | ✅ |
| Subscriptions | `src/modules/Subscriptions/` | 42 | ✅ | ✅ |
| Licenses (leases 72 h) | `src/modules/Licenses/` | 42 | ✅ | ✅ |
| BillingDocuments (facturas externas) | `src/modules/BillingDocuments/` | 69 | ✅ | ✅ |
| Integrations (M2M + Sync Digest) | `src/modules/Integrations/` | 59 | ✅ | ✅ |

### 4.2. Módulos pendientes (solo scaffolding `Placeholder.cs`)

| Módulo | Especificación aprobada | Estado |
| :--- | :--- | :--- |
| Privacy | Doc 13 ✅ | Placeholder (0 %) |
| Notifications | Doc 15 ✅ | Placeholder (0 %) |
| SecurityIncidents | Doc 14 ✅ | Placeholder (0 %) |
| Administration | Doc 15 ✅ | Placeholder (0 %) |

### 4.3. Componentes transversales

| Componente | Estado | Evidencia |
| :--- | :--- | :--- |
| BuildingBlocks (RLS interceptor, OTel, mediador) | ✅ | `src/buildingblocks/` |
| API host (composición, JWT ES256, JWKS, RFC 9457) | ✅ | `src/api/Cmp.Api/Program.cs` |
| Worker host | ✅ Jobs hospedados para auditoría, Outbox, ciclo de vida de suscripciones/licencias y entregas de webhook | `src/worker/Cmp.Worker/Program.cs` |
| Frontend | ⚠️ ~5 % — solo `shared/` (formatters DD/MM/YYYY y 1.234,56, cliente OpenAPI generado); `app/`, `app-company/`, `app-platform/` vacíos | `src/frontend/src/` |
| Contratos OpenAPI | ⚠️ ~70 rutas documentadas (Waves 1–3); faltan endpoints de Privacy, SecurityIncidents, Administration | `contracts/openapi/v1/cmp-api.v1.yaml` |
| Entornos Staging/Production | ⚠️ Compose, imágenes y despliegue SSH parametrizado preparados; Staging sigue deshabilitado sin host/secrets. Production continúa opt-in y requiere aprobación del environment. | `deploy/staging/`, `.github/workflows/cd-deploy.yml` |

**Avance implementación: 45 %** (12/16 módulos con implementación real; frontend sin vistas).

### 4.4. Verificación de exclusiones §2.2

✅ **Sin violaciones detectadas.** Búsqueda exhaustiva de `amount|currency|price|tax|iva|importe|moneda` en `src/**/*.cs` sin resultados de lógica monetaria. El uso de `bytea` en `src/modules/Identity/.../0001_create_identity.sql` corresponde a hashes y cifrados de PII (permitido; la prohibición §13.1 aplica al contenido de documentos). ADR-0007 y las pruebas de arquitectura (`tests/architecture/`) refuerzan la exclusión.

---

## 5. Pruebas y CI/CD (peso 15 %)

| Ítem | Estado | Evidencia |
| :--- | :--- | :--- |
| Pruebas no integración | ✅ 729 pruebas en 15 proyectos (módulos, BuildingBlocks, arquitectura y contratos); 4 proyectos de módulos aún sin pruebas (Notifications, Privacy, SecurityIncidents, Administration) | `tests/` |
| Pruebas de integración (Testcontainers PG + MinIO) | ✅ 13 suites | `tests/integration/Cmp.IntegrationTests/` |
| Pruebas de arquitectura (NetArchTest) | ✅ | `tests/architecture/Cmp.ArchitectureTests` |
| Pruebas de contratos | ✅ | `tests/contracts/Cmp.ContractTests` |
| CI (build, format, vulnerable, Spectral, oasdiff, Gitleaks, frontend) | ✅ | `.github/workflows/ci.yml` |
| CD Development | ⚠️ Entorno efímero con smoke tests reales; sin proveedor de hosting (W4-T8) | `.github/workflows/cd-deploy.yml` |
| **Umbral de cobertura ≥ 80 % Dominio/Aplicación** | ✅ **Resuelto (W2-T2):** gate con `-assemblyfilters` (sintaxis ReportGenerator 5.x) sobre todos los ensamblados `Domain/Application` implementados (placeholders excluidos) y fallo real si el agregado < 80 %; medición local: **84,2 %** agregado con Integrations incluido (W3-T7, 18/12/2026) | `.github/workflows/ci.yml` (job `backend-ci`, paso "Coverage threshold") |
| E2E Playwright | ✅ E2E-1 a E2E-15 contra un doble del API validado con el contrato (W4-T7) | `src/frontend/e2e/` |
| Validación Staging / PITR | ⚠️ PITR local GREEN (PostgreSQL 17/MinIO: target, auditoría y crypto-shredding verificados); Staging real, E2E del entorno y aprobación de Production pendientes (W4-T8 parcial). | `scripts/pitr-restore-drill.sh`, `docs/operations/GO-LIVE.md` |

**Avance pruebas/CI: 60 %.**

---

## 6. Próxima Tarea de Desarrollo

**Criterio de inicio (§26):** *no comenzar a desarrollar un módulo hasta que su especificación, contratos, reglas de negocio, criterios de aceptación y pruebas hayan sido revisados y aprobados.* Todos los módulos con código pendiente (Waves 2–3) tienen especificación aprobada (Docs 08–11), por lo que la implementación puede continuar.

**W3-T3 completada (2026-12-14, PR #13 integrado en `main`):**
- ✅ `AnniversaryCalculator` (Doc 07 §3.3): próximo vencimiento por aniversario en la Zona Horaria Comercial Oficial (`America/Montevideo`), persistido en UTC; día 31 en meses cortos vence el último día.
- ✅ `SubscriptionLifecycleJob` (Doc 07 §3.2): ciclo diario con renovación anticipada idempotente (15 días, evento `SubscriptionRenewalRequested` para W3-T4), transición a gracia configurable (§8.1) y corte por expiración sin extensión gratuita (§8.3) con `SubscriptionExpired` de alta prioridad en el Outbox.
- ✅ `LicenseExpirationJob`: expira licencias Active/Suspended de suscripciones expiradas y encola `LicenseSuspended` (Push Revocation, §11.8), auditado.
- ✅ `OutboxDispatcherJob` hospedado en `Cmp.Worker` (`OutboxDispatcherService`, constitution §11.5, ADR-0004).
- ✅ Pruebas: 40 unitarias de Subscriptions (incl. aniversarios 31/abril, 31/feb, bisiesto), 38 de Licenses; 3 de integración I2/I4/I5/I8 sobre PostgreSQL real con verificación de Outbox.
- ✅ Cobertura: `Licenses.Domain` **90,7 %**, `Licenses.Application` **88,9 %** (≥ 80 %, §22.2); agregado Domain/Application **87,8 %**.

**W3-T4 completada (2026-12-14, rama `feat/W3-T4-billing-documents`):**
- ✅ Agregado `Invoice` (Doc 08 §2.1, constitution §9.1): registro de facturas externas con cero datos monetarios (I-1, ADR-0007), ítems `InvoiceItem` con cobertura `[start, end)` por suscripción/módulo, inmutabilidad (I-2) y anulación idempotente con motivo (I-7).
- ✅ `CoverageGapDetector` (Doc 08 §4.2): resta de intervalos semi-abiertos `[a,b)`; solo las facturas `Paid` sustentan cobertura (§4.1); la anulación de una factura `Paid` con hueco emite `InvoiceVoidedCoverageGap` de alta prioridad (Push Revocation, §11.8).
- ✅ Anulación de factura `Paid` exclusiva con confirmación administrativa especial (I-4, constitution §9.4); reemplazo enlazado 1:1 (`InvoiceReplacement`, Doc 02 §3.5).
- ✅ Consumidor de `SubscriptionRenewalRequested` (Doc 08 §8.3): genera facturas de renovación `Pending` idempotentes con referencia determinista `RENEWAL-{subscriptionId}-{periodEnd}`.
- ✅ Migración `cmp_billing` con RLS estricta por `company_id` en las 3 tablas, unicidad de referencias externas vigentes (I-7) y auditoría (§14).
- ✅ Endpoints `/api/v1/billing-documents*` (RFC 9457, español §23.1) contratados en `cmp-api.v1.yaml`; eventos `InvoiceRegistered`, `InvoicePaid`, `InvoiceVoided` en `contracts/events/v1/`.
- ✅ Pruebas: 45 unitarias (dominio, detector de huecos, handlers, consumidor) + 4 de integración (RLS cross-tenant, unicidad, Outbox) sobre PostgreSQL real.
- ✅ Cobertura: `BillingDocuments.Domain` **88 %**, `BillingDocuments.Application` **90,8 %** (≥ 80 %, §22.2); agregado **89,9 %**.

**W3-T5 completada (2026-12-16, rama `feat/W3-T5-commercial-status-engine`):**
- ✅ `CommercialStatusEngine` (Doc 08 §5.1): jerarquía determinista `EnMora > Pendiente > AlDia > SinActividad`, conteos de vencidas/no vencidas y día comercial en `America/Montevideo` con persistencia UTC.
- ✅ `CommercialStatusEvaluationJob` (Doc 08 §5.3): evaluación horaria y bajo demanda ante `InvoiceRegistered`/`InvoicePaid`/`InvoiceVoided`; idempotencia por `(evaluation_date, company_id)`; solo empresas `Active`/`Suspended`.
- ✅ Eventos y contratos: `CompanyDelinquencyTriggered`, `CompanyDelinquencyResolved`, `CompanyDelinquencyThresholdExceeded` y `CompanyDelinquencyRegularized` con JSON Schema v1.
- ✅ Worker: consumo desde el Outbox, suspensión de empresa y de todas las licencias Active al superar el umbral, reactivación automática sin extensión de cobertura, activación de licencias por `InvoicePaid` y suspensión por `InvoiceVoidedCoverageGap`.
- ✅ API de solo lectura `GET /api/v1/companies/{id}/commercial-status` y consulta interna `IBillingDocumentsApi` (estado comercial, conteo de vencidas y detalle de factura).
- ✅ Migración `0002_commercial_status_evaluations.sql` con RLS por `company_id` y pruebas `U1–U18` / `I1–I16` (16 pruebas de integración nuevas); cobertura `BillingDocuments` Dominio+Aplicación **93,1 %** (agregado Domain/Application **83,6 %**).

**W3-T6 completada (2026-12-17, PR #16 integrado en `main`):**
- ✅ Módulo `Integrations`: credenciales M2M con `ClientId` estable, secreto de visualización única, rotación sin downtime con ventana de gracia, revocación inmediata y *sweeper* de rotaciones vencidas (Doc 09 §2–3).
- ✅ Intercambio Basic por token M2M opaco de 10 min, aprobación de capacidades por producto y `CapabilityEnforcementMiddleware` con techo M2M (Doc 09 §4).
- ✅ Migración `cmp_integrations` global con `m2m_credentials` y `product_capability_approvals`; auditoría de operaciones sensibles sin exponer secretos.
- ✅ Pruebas: 47 unitarias y 12 de integración (`I1–I15`); corrección de falsos positivos de Gitleaks en `PrincipalHttpContextItem`.

**W3-T7 completada (2026-12-18, rama `feat/W3-T7-sync-digest-rfc9457`):**
- ✅ `GET /api/v1/companies/{id}/sync-digest?productId=...` (Doc 09 §5): digest SHA-256 determinista del estado autoritativo, `stateEpoch` monótono persistido por `(company_id, product_id)`, `ETag` débil e `If-None-Match` → `304 Not Modified` sin cuerpo.
- ✅ Autenticación Modo 2/3 M2M exclusiva con capacidad `integrations.sync-digest.read`, verificación de `productId` de la credencial (`403`) y alcance por licencias del producto (`404` anti-enumeración, incluyendo empresas suspendidas para detectar drift).
- ✅ Ampliación de APIs públicas: `ILicensesApi.ListByCompanyAndProductAsync` e `IAuthorizationApi.GetEffectivePermissionsFingerprintAsync`; snapshot canónico de empresa, licencias, suscripciones, cupo y permisos efectivos.
- ✅ Migración `0002_sync_digest_states.sql` con RLS por `company_id` y seed de epochs; `stateEpoch`/`permissionsEpoch` se conservan entre reinicios.
- ✅ Gobernanza global RFC 9457: correlación end-to-end con `X-Correlation-Id`, `application/problem+json` para errores de dominio, excepciones no controladas y respuestas vacías; `code` estable por defecto.
- ✅ Pruebas: U11–U13 del calculator/servicio, pruebas de entidad, `I12–I15`, `I18`, `I19`, más verificación Basic/JWT y capacidad ausente; cobertura `Integrations` Dominio+Aplicación **90,2 %**, agregado **84,2 %**.
- ✅ OpenAPI `1.10.0`, changelog y cliente TypeScript regenerado.

### Tarea actual: **W4-T8 — Validación en Staging, Prueba de Restauración y Go-Live**

W4-T8 está **parcial/en progreso**, no aprobada para Go-Live. El 24/12/2026 el drill local quedó GREEN: migraciones EXPAND idempotentes, restauración al target, escritura post-target excluida, cadena de auditoría íntegra y clave destruida/ciphertexts irrecuperables. Los Dockerfiles y el despliegue SSH parametrizado están preparados; el despliegue real está bloqueado hasta elegir/provisionar hosting y configurar secretos. Production sigue deshabilitado. Las pruebas Playwright actuales usan un doble local del API, por lo que aún hace falta una validación E2E con datos sintéticos contra Staging.

Los bloqueos de W4-T7b permanecen abiertos antes de Production: administración DB-backed de `CMP Admin`, MFA/TOTP compartido, migración/flujo de `documentId`, asignación del rol invitado y permisos acotados de `CMP Admin Operational`/`Privacy Administrator`. También faltan los proveedores externos de Secret Manager y correo. Ver [runbook Go-Live](operations/GO-LIVE.md) para el checklist, variables y responsabilidades.

---

## 7. Defectos y Riesgos Detectados

1. **~~Gate de cobertura insuficiente (§22.2)~~ RESUELTO (W2-T2):** el gate ahora usa `-assemblyfilters` (sintaxis ReportGenerator 5.x) sobre todos los ensamblados `Domain/Application` implementados y falla si el agregado < 80 % (medición local: 87,7 %). Los 4 módulos placeholder permanecen excluidos hasta su implementación; Integrations se incorporó al gate en W3-T7.
2. **~~Worker sin jobs hospedados~~ RESUELTO (W2-T2 + W3-T3 + W3-T4):** `AuditChainVerificationJob`, `OutboxDispatcherJob`, el ciclo de vida de suscripciones/licencias y la entrega de webhooks están hospedados en `src/worker/Cmp.Worker/Program.cs`.
3. **~~Tracker desactualizado~~ RESUELTO (W2-T2 + W3-T3 + W3-T4 + W3-T6 + W3-T7):** W2-T2, W3-T3, W3-T4, W3-T6 y W3-T7 están marcadas `[x]` con sus entregables completos.
4. **Doc 17 sin aprobar:** único documento §26 en estado "Propuesta"; debe aprobarse antes del cierre de la fase de diseño (§26).
5. **~~Cambios sin commitear~~ RESUELTO:** W3-T6 está integrada en `main`; W3-T7 se publica en su rama para revisión.
6. **Cobertura por ensamblado desigual (deuda técnica):** el gate es agregado (84,2 % con Integrations incluido); `Modules.Domain` (74,8 %), `BuildingBlocks.Application` (75,3 %) y `Events.Domain` (79,7 %) están por debajo de 80 % individualmente. `Licenses.Domain` quedó en 90,7 % tras W3-T3. Deuda a cerrar en las waves correspondientes.
