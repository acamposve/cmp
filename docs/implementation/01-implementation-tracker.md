# Central Management Platform (CMP) — Tracker Maestro de Implementación

**Base Normativa:** `constitution.md` v0.2.1 | Documentos de Arquitectura `01` al `17`  
**Playbook:** `docs/implementation/00-implementation-playbook.md`  
**Última actualización:** 24/12/2026

---

## Resumen de Progreso Global

| Wave | Fase / Dominio | Tareas Totales | Completadas | Estado |
| :--- | :--- | :---: | :---: | :--- |
| **Wave 0** | Cimientos, BuildingBlocks y Contratos Base | 6 | 6 | Completada |
| **Wave 1** | Núcleo: Companies, Identity & Authorization | 6 | 6 | **Completada (100 %)** |
| **Wave 2** | Transversales: Audit, Events & Documents | 6 | 6 | Completada |
| **Wave 3** | Comercial: Products, Subscriptions, Billing & Integrations | 8 | 8 | Completada |
| **Wave 4** | Cumplimiento, Operación, Frontend & Staging | 8 | 7 | En progreso (W4-T1–T7 completadas) |
| **TOTAL** | **Proyecto CMP v1.0** | **34** | **33** | **97 %** |

**Estado de tareas:** `[x]` completada, `[~]` parcial/bloqueada, `[ ]` pendiente.

---

## Wave 0 — Cimientos del Monorepo, BuildingBlocks y Contratos Base

*Objetivo:* Establecer la estructura física del monorepo, paquetes compartidos, interceptor transaccional RLS, infraestructura local y contratos raíz.

| ID | Tarea | Spec Ref. | Criterio de Terminación (DoD) | Estado |
| :--- | :--- | :--- | :--- | :---: |
| **W0-T1** | **Scaffolding del Monorepo y Solución .NET 10** | Doc 01 §3 | Árbol de directorios completo (`/src`, `/contracts`, `/docs`, `/tests`, `/deploy`, `/scripts`), `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig` y proyectos vacíos de los 16 módulos + `Cmp.Api` + `Cmp.Worker`. | [x] |
| **W0-T2** | **BuildingBlocks Core (`Domain`, `Application`, `Contracts`)** | Doc 01 §3.2, §4 | `AggregateRoot`, `Entity`, `ValueObject`, `IDomainEvent`, `Result`, generador `UUID v7`, `TimeProvider` UTC, behaviors de mediador (validación, logging sanitizado, unidad de trabajo). | [x] |
| **W0-T3** | **BuildingBlocks Infrastructure (RLS Interceptor & OTel)** | Doc 01 §5.4, Doc 15 §4 | `TenantSessionInterceptor` (`DbTransactionInterceptor` con `set_config` parametrizado), `CmpDbContextBase`, `TenantDbConnectionFactory`, configuración OpenTelemetry (métricas, logs JSON sanitizados, trazas `X-Correlation-Id`). | [x] |
| **W0-T4** | **Suite `Cmp.ArchitectureTests` (`NetArchTest`)** | Doc 01 §4.5, Doc 17 §2.1 | Pruebas de frontera entre los 16 módulos, aislamiento de capas, prohibición de `BYTEA`, prohibición de campos monetarios y verificación de `ITenantEntity`. | [x] |
| **W0-T5** | **Contratos Raíz OpenAPI, JSON Schema y ADRs** | Doc 01 §6, Doc 09 §6, Doc 10 §2 | `contracts/openapi/v1/cmp-api.v1.yaml` (RFC 9457, auth schemes), `contracts/events/v1/envelope.v1.json`, `scripts/validate-contracts.sh` y ADRs `0000` al `0009`. | [x] |
| **W0-T6** | **Entorno Local (`docker-compose`) y Pipeline CI Base** | Doc 15, Doc 17 §3-4 | `deploy/compose/docker-compose.yml` (PostgreSQL 17, MinIO, OTel Collector), roles SQL (`cmp_app`, `cmp_worker`, `cmp_admin_bypass`, `cmp_migrator`) y workflow CI de PR. | [x] |

---

## Wave 1 — Núcleo de Aislamiento, Identidad y Autorización

*Objetivo:* Habilitar empresas multi-tenant con RLS real, identidad global con Crypto-Shredding, MFA, sesiones y motor de permisos efectivos.

| ID | Tarea | Spec Ref. | Criterio de Terminación (DoD) | Estado |
| :--- | :--- | :--- | :--- | :---: |
| **W1-T1** | **Módulo `Companies` (Dominio, App y Persistencia RLS)** | Doc 02 §3.1, Doc 03 §2-3 | Entidad `Company`, Value Objects (`TaxIdentification`, `CountryCode`, `PhoneE164`, etc.), máquina de estados (`Active`, `Suspended`, `Deactivated`), `ICompaniesApi`, esquema `cmp_companies` y pruebas `U1–U10`. | [x] |
| **W1-T2** | **Endpoints `Companies` y Pruebas de Aislamiento RLS** | Doc 03 §4-5 | `MapCompaniesEndpoints` (`/api/v1/companies`), bypass auditado de `CMP Admin`, 404 anti-enumeración y pruebas Testcontainers `I1–I15` verificando las 5 capas de aislamiento. | [x] |
| **W1-T3** | **Módulo `Identity` Core (GlobalUser, Criptografía y MFA)** | Doc 02 §3.2, Doc 04 §2-3 | `GlobalUser`, `CompanyMembership`, `UserSession`, `RefreshToken`, `UserMfaFactor`, hashing Argon2id, cifrado PII AES-256-GCM con claves individuales + HMAC pepper, `IIdentityApi`. | [x] |
| **W1-T4** | **Flujos de Autenticación, JWT ES256, JWKS y Break-Glass** | Doc 04 §3-6 | Endpoints `/api/v1/auth/*`, `/invitations/*`, `/sessions/*`, firma ES256 con `kid` + `/.well-known/jwks.json`, `switch-context`, detección de robo de refresh token, cuenta break-glass y pruebas `U1–U12`, `I1–I15`. | [x] |
| **W1-T5** | **Módulo `Authorization` (Algoritmo EffectivePermissionResolver)** | Doc 02 §3.9bis, Doc 05 §2-3 | `Role` (estándar/personalizado), `MembershipProductRole`, `MembershipPermissionOverride`, algoritmo formal con *Deny-overrides*, expiración automática y techo de plan, separación `cmp-platform`, `IAuthorizationApi`. | [x] |
| **W1-T6** | **Cierre de Wave 1: Integración End-to-End del Núcleo** | Doc 03/04/05, playbook W1-T6 | Cableado inter-módulo real en `Cmp.Api` (JWT ES256 + JWKS, middleware de tenant, RFC 9457 + `X-Correlation-Id`), suite E2E `Wave1CoreIntegrationTests` (6 flujos HTTP + PostgreSQL 17 real) y verificación completa 0 warnings / 0 errors. | [x] |

---

## Wave 2 — Infraestructura Transversal (Auditoría, Eventos y Documentos)

*Objetivo:* Garantizar trazabilidad criptográfica inmutable, bus de eventos resiliente con webhooks HMAC y gestión documental PDF en S3/MinIO.

| ID | Tarea | Spec Ref. | Criterio de Terminación (DoD) | Estado |
| :--- | :--- | :--- | :--- | :---: |
| **W2-T1** | **Módulo `Audit` (Hash Chaining, Particiones y Sanitizador)** | Doc 02 §3.8, Doc 11 §2-4 | `AuditEntry`, `AuditChain` (génesis + SHA-256 canónico), particionamiento mensual `PARTITION BY RANGE (occurred_at)`, `pg_advisory_xact_lock`, triggers anti-mutación, `AuditPayloadSanitizer` *fail-closed*, `IAuditRecorder`. | [x] |
| **W2-T2** | **Verificación de Cadena, Retención y Endpoints `Audit`** | Doc 11 §4.3, §5-6 | `AuditChainVerificationJob`, `AuditPartitionManager` (`DETACH PARTITION` + checkpoints), script `verify-audit-chain.ps1`, auto-auditoría de consultas/exportaciones y pruebas `U1–U12`, `I1–I20`. | [x] |
| **W2-T3** | **Módulo `Events` (Transactional Outbox y Worker Poller)** | Doc 02 §3.7, Doc 10 §2-4 | `IOutboxWriter`, `OutboxPoller` con `FOR UPDATE SKIP LOCKED` y orden prioritario `HighPriorityRevocation`, `OutboxRecoverySweeper`, abstracción `IEventPublisher`/`IEventBus` y 11 JSON Schemas v1. | [x] |
| **W2-T4** | **Webhooks HMAC-SHA256, Push Revocation y Dead Letter** | Doc 10 §5-7 | `WebhookDispatcher` con *fan-out* multi-endpoint, firma HMAC con anti-replay ±5 min, backoff exponencial con jitter, clasificación errores transitorios vs. permanentes, Dead Letter y pruebas `U1–U15`, `I1–I20`. | [x] |
| **W2-T5** | **Módulo `Documents` (`IDocumentStorage` y Pipeline PDF)** | Doc 02 §3.9, Doc 12 §2-3 | `DocumentMetadata` (cero `BYTEA`), `MinIoDocumentStorage` / `S3DocumentStorage`, `StorageKey` aislado por tenant, `PdfValidationPipeline` en streaming (≤ 10 MB, firma `%PDF-`, `%%EOF`, bloqueo `/JS`/`/OpenAction`, SHA-256). | [x] |
| **W2-T6** | **Proxy PDF Seguro, Cuotas y Conservación Permanente** | Doc 12 §4-5 | Endpoints `/content`, `/download`, `/archive`, `/physical-delete` (solo `CMP Admin Full` + step-up MFA), inmunidad de `InvoiceOriginal`, `DocumentIntegrityReconciliationJob` y pruebas `U1–U13`, `I1–I26`. | [x] |

---

## Wave 3 — Motor Comercial, Suscripciones, Facturación e Integraciones

*Objetivo:* Implementar el catálogo comercial, el ciclo de vida de suscripciones/licencias, las facturas externas con motor de mora y la API M2M/Sync Digest.

| ID | Tarea | Spec Ref. | Criterio de Terminación (DoD) | Estado |
| :--- | :--- | :--- | :--- | :---: |
| **W3-T1** | **Módulos `Products` y `Modules` (Catálogo y Retiro)** | Doc 02 §3.3, Doc 06 §2-5 | Agregados `Product` y `Module` (UUID v7, sin versiones técnicas ni infraestructura), retiro comercial irreversible respetando derechos adquiridos, flujo de aprobación de capacidades por `CMP Admin Full`, `IProductsApi`, `IModulesApi`, pruebas `U1–U10`, `I1–I15`. | [x] |
| **W3-T2** | **Módulos `Subscriptions` y `Licenses` (Ciclo de Vida, Signed License Leases 72 h y Push Revocation)** | Doc 02 §3.4/§3.6, Doc 07 §§2-6, constitution §§8-11 | Agregados `Subscription` (cupo, módulos y capacidades contratadas; el vencimiento del período jamás suspende — solo mora confirmada o cancelación explícita) y `License` (Push Revocation con `HighPriorityRevocation` en Outbox), `Signed License Lease` ES256 de 72 h verificable en JWKS, `ISubscriptionsApi`/`ILicensesApi` con adaptadores reales de cupo y techo de plan, RLS por `company_id`, pruebas `U1–U14` (30+30 unitarias) e integración. | [x] |
| **W3-T3** | **Módulo `Licenses` y *Signed License Leases* (72h)** | Doc 02 §3.6, Doc 07 §2, §5-6 | Agregado `License`, job diario de renovaciones anticipadas (15 días) y períodos de gracia, emisión y firma JWS ES256 de `SignedLicenseLease` (72 h) con $\min(\text{lease.expires\_at}, \text{license.coverage\_end\_at})$, pruebas `U1–U12`, `I1–I17`. | [x] |
| **W3-T4** | **Módulo `BillingDocuments` (Facturas Externas y Cobertura)** | Doc 02 §3.5, Doc 08 §2-4 | Agregados `Invoice` (cero importes), `InvoiceItem` (períodos `[start, end)`), `InvoiceReplacement`, inmutabilidad, anulación de `Paid` exclusiva de `CMP Admin Full` + step-up MFA, `CoverageGapDetector` (solo facturas `Paid` sustentan cobertura). | [x] |
| **W3-T5** | **Motor de Estado Comercial y Política de Mora** | Doc 08 §5-7 | `CommercialStatusEngine` (`En mora > Pendiente > Al día > Sin actividad`), umbral 1 vs. 2+ facturas vencidas, eventos `CompanyDelinquencyThresholdExceeded` / `Regularized`, reactivación automática sin extensión gratuita y pruebas `U1–U18`, `I1–I16`. | [x] |
| **W3-T6** | **Módulo `Integrations` (Credenciales M2M y Rotación)** | Doc 02 §3.9ter, Doc 09 §2-4 | `M2mCredential` con `ClientId` estable y coexistencia de hasta 2 secretos activos (`SecretHash` + `RotatedSecretHash` HMAC-SHA256 con pepper), `CredentialRotationSweeper`, validación dual (Modo 3) y `CapabilityEnforcementMiddleware`. | [x] |
| **W3-T7** | **Endpoint `Sync Digest` y Gobernanza RFC 9457** | Doc 09 §5-6 | `GET /api/v1/companies/{id}/sync-digest` (hash SHA-256 canónico + `ETag`/`304 Not Modified`), manejador global de errores RFC 9457 (`application/problem+json`) con `X-Correlation-Id` y pruebas `U1–U13`, `I1–I20`. | [x] |
| **W3-T8** | **Contratos OpenAPI Completos de Waves 1–3** | Doc 09 §6.1, Doc 17 §2.1 | `cmp-api.v1.yaml` completo con todos los endpoints de backend documentados, validado con `Spectral` + `oasdiff` y cliente TypeScript regenerado. | [x] |

---

## Wave 4 — Cumplimiento, Operación, Frontend SPA y Despliegue

*Objetivo:* Completar privacidad/GDPR, incidentes de seguridad, notificaciones/dashboard, el frontend administrativo en React y la validación en Staging.

| ID | Tarea | Spec Ref. | Criterio de Terminación (DoD) | Estado |
| :--- | :--- | :--- | :--- | :---: |
| **W4-T1** | **Módulo `Privacy` (Consentimientos y Solicitudes ARCO/GDPR)** | Doc 13 §2-3, §5 | `ConsentRecord` con historial append-only `consent_transitions`, `DataSubjectRequest` con SLA (`PrivacySlaJob`), política RLS dual (titular vs. `Company Administrator` vs. `Privacy Administrator`), `IPrivacyApi`. | [x] |
| **W4-T2** | **Orquestación de Crypto-Shredding y Bloqueos Legales** | Doc 13 §4-5 | Ejecución de `Erasure`/`Anonymization` coordinada con `Identity`, validación de bloqueos legales previos, verificación de irrecuperabilidad en respaldos y pruebas `U1–U10`, `I1–I24`. | [x] |
| **W4-T3** | **Módulo `SecurityIncidents` y Detección de Anomalías** | Doc 14 §2-5 | `SecurityIncident` con timeline append-only, distinción formal frente a `dead_letter_messages`, pipeline de detección de anomalías con contención acotada (sin suspender empresas), retención 90d logs / permanente incidentes, pruebas `U1–U10`, `I1–I24`. | [x] |
| **W4-T4** | **Módulos `Notifications` y `Administration` (Dashboard)** | Doc 15 §5-6 | Notificaciones transaccionales críticas obligatorias a todos los `Company Administrators` activos vía Outbox, preferencias operativas de `CMP Admin`, dashboard de solo lectura (contadores enteros, cero importes) y pruebas `U1–U10`, `I1–I26`. | [x] |
| **W4-T5** | **Frontend Base (Sesión Segura, Regionalización y Portales)** | Doc 16 §2-4 | App React + TS, cliente OpenAPI generado, Access Token solo en memoria + cookie Refresh HttpOnly con defensa CSRF, formateadores `DD/MM/YYYY`, `1.234,56`, español exclusivo, layouts `Portal de Plataforma` y `Portal de Empresa`. | [x] |
| **W4-T6** | **Frontend Vistas de Negocio, Visualizador PDF y Permisos** | Doc 16 §3.2-3.3, §4.3, §5 | Flujos UI de login multi-empresa, `switch-context`, step-up MFA, visualizador PDF integrado bajo CSP estricta, vistas de empresas/facturas/licencias/auditoría/privacidad/dashboard y pruebas unitarias `U1–U12`. | [x] |
| **W4-T7** | **Suite E2E Playwright y Puertas de Calidad CI/CD** | Doc 16 §5.2, Doc 17 §2, §4 | Pruebas E2E `E2E-1` a `E2E-15` en verde, pipeline completo en GitHub Actions (cobertura ≥ 80 %, Roslyn, Trivy, licencias, Gitleaks), despliegue automático a `Development`. | [x] |
| **W4-T7b** | **Remediación de Seguridad, Autorización y Contrato (hallazgos de W4-T7)** | constitution §4.2, §21.4; Doc 04 §4.1, §6.4; Doc 05 §3; Doc 16 §4.3 | Política de reserva fail-closed: las 119 operaciones protegidas de `cmp-api.v1.yaml` responden 401 sin token (matriz derivada del contrato en CI); login `identifier`, desafío MFA con token restringido `mfa_challenge`, inscripción TOTP con semilla pendiente y claim `role` canónico verificados contra el backend real; `InvoiceSummary.documentId`, `GET /memberships` y `GET /documents` en el contrato 1.17.0. | [x] |
| **W4-T8** | **Validación en `Staging`, Prueba de Restauración y Go-Live** | Doc 15 §3.2, Doc 17 §3-5 | Dockerfiles y despliegue SSH parametrizado preparados; `cmp_migrator` aplicó 18 migraciones EXPAND y confirmó idempotencia; PITR local GREEN (3 entradas pre-target, 0 post-target, cadena de auditoría íntegra y clave/ciphertexts destruidos). **Parcial/bloqueada:** Staging real, proveedores/secretos, pruebas E2E contra Staging y aprobación de Production pendientes. Ver [runbook Go-Live](../operations/GO-LIVE.md). | [~] |

---

## Registro de Decisiones y Desviaciones Durante Implementación

*(Cualquier ajuste técnico menor detectado durante la codificación se registra aquí; los cambios arquitectónicos, de seguridad o reglas de negocio requieren ADR formal en `docs/adr/` y aprobación explícita del propietario según `constitution.md` §21.4).*

| Fecha | Tarea | Descripción del hallazgo / ajuste | ADR / Aprobación |
| :--- | :--- | :--- | :--- |
| 23/12/2026 | W4-T7 | **Causa del fallo de CD (0 jobs):** un `: ` dentro de un `run:` en escalar plano hacía inválido el YAML de `cd-deploy.yml` y GitHub descartaba el workflow. Corregido con bloque literal. | Ajuste técnico |
| 23/12/2026 | W4-T7 | **`Development` es efímero:** el job migra, arranca el artefacto publicado y prueba `/health/live` y `/health/ready` contra PostgreSQL y MinIO reales, pero no hay proveedor de hosting. Staging y Production quedan desactivados (`vars.STAGING_ENABLED`) y Trivy analiza dependencias publicadas, no imágenes (no hay Dockerfiles). | Pendiente en W4-T8 |
| 23/12/2026 | W4-T7 | **E2E contra un doble del API** validado con `cmp-api.v1.yaml`. No prueba la integración SPA–backend real, que hoy no completa el login (fila siguiente). Brecha de contrato: `InvoiceSummary.documentId`. | **Resuelto en W4-T7b** (contrato 1.17.0; smoke test contra backend real) |
| 23/12/2026 | W4-T7 | **Defectos de Identity:** el login espera `Email` en lugar de `identifier`; el desafío MFA devuelve `sessionId` vacío y no se persiste; la inscripción TOTP regenera la semilla al confirmar; el claim `role` lleva el estado de la membresía; `DELETE /sessions/{id}` siempre responde 404. | **Resuelto en W4-T7b** (aprobado por el propietario, §21.4) |
| 23/12/2026 | W4-T7 | **Autorización ausente:** 35 operaciones que el contrato declara con Bearer no responden 401 sin token (entre otras `Companies`, `Authorization`, `Documents`, `Audit` y `Events`); `POST /companies` anónimo llega a la validación de dominio con contexto de plataforma. | **Resuelto en W4-T7b** (aprobado por el propietario, §21.4) |
| 23/12/2026 | W4-T7 | **`IContainmentPort` sin implementación:** impedía arrancar el API en `Development`. Se registra como opcional; la contención automática (Doc 14 §3.4) sigue sin ejecutarse en ningún host. | Pendiente |
| 23/12/2026 | W4-T7 | **Cobertura:** la puerta exige ≥ 80 % por capa (Domain y Application), no por módulo como pide Doc 17 §2.2 regla 3; varios módulos están por debajo (el informe de CI los desglosa). | Pendiente |
| 23/12/2026 | W4-T7b | **Matriz 401 derivada del contrato:** `AnonymousAccessMatrixTests` recorre todas las operaciones con seguridad de `cmp-api.v1.yaml` (119) y exige 401 sin credenciales; además exige que toda operación del contrato tenga ruta en el host y que las anónimas sean exactamente las 10 aprobadas. Sobre `main` la matriz detecta 42/117 operaciones sin 401 (W4-T7 registró 35 con otra sonda); en la rama, 0/119. | Resuelto |
| 23/12/2026 | W4-T7b | **Escalada de privilegios adicional detectada:** `IsPlatformAdmin` se deducía de "usuario sin membresías" y `POST /users` es anónimo, por lo que cualquier usuario auto-registrado obtenía `CMP Admin Full`. Ahora el rol de plataforma sale SOLO del directorio `Identity:PlatformAdministrators` (comparación por `email_hash`, vacío = nadie). La gestión en BD de cuentas CMP Admin (Doc 05 §6.7) sigue sin implementar. | **Pendiente** (gestión de CMP Admin, antes de Go-Live) |
| 23/12/2026 | W4-T7b | **Defectos adicionales de MFA y sesión corregidos:** el desafío TOTP no se registraba (`/mfa/verify` respondía siempre `mfa_challenge_expired`); los repositorios no cargaban `MfaFactors` (el login nunca exigía el desafío de un factor inscrito); `/mfa/enroll` aceptaba un `userId` ajeno; `select/switch-context`, `logout` y `GET /sessions` no ligaban la sesión al `sub` del Bearer; `POST /invitations` sin contexto se ejecutaba con el `companyId` del cuerpo; `MembershipOption.role` llevaba el estado. | Resuelto |
| 23/12/2026 | W4-T7b | **Bypass de plataforma solo para `CMP Admin Full`:** con el claim `role` canónico, `CMP Admin Operational` y `Privacy Administrator` habrían activado `IsPlatformAdmin` y heredado operaciones exclusivas de Full (p. ej. anular una factura pagada, I-4). `StandardRoles.ActivatesPlatformContext` limita el bypass a Full; los otros dos roles quedan sin bypass (fail-closed) hasta implementar sus permisos acotados. | Resuelto (permisos de Operational/Privacy: **Pendiente**) |
| 23/12/2026 | W4-T7b | **Vista Documentos y visor PDF rotos contra backend real** (los detectó el smoke test): `GET /documents`, `/content` y `/download` pedían el tipo concreto `DocumentsApi`, no registrado en DI (500); y `OpenVerifiedStreamAsync` hacía *seek* sobre el stream de S3, que no lo admite. Se registra el tipo concreto y se copia a memoria el stream no posicionable antes de verificar el SHA-256. Prueba HTTP nueva en `DocumentsIntegrationTests`. | Resuelto |
| 23/12/2026 | W4-T7b | **Tokens restringidos:** `mfa_enrollment` y el nuevo `mfa_challenge` (TTL 5 min, ligado a `session_id`) no satisfacen la política por defecto ni la de reserva; solo `/mfa/verify` y `/mfa/enroll` los admiten (política `MfaStep`). En endpoints de negocio responden 403 (token válido sin alcance, RFC 6750). | Resuelto |
| 23/12/2026 | W4-T7b | **`InvoiceSummary.documentId` siempre `null`:** el campo existe en el contrato, pero `Invoice` no persiste vínculo con `Documents` (`externalDocumentRef` es la referencia del sistema de facturación externo). Persistirlo exige migración *expand* y un flujo de alta con `documentId`. | **Pendiente** |
| 23/12/2026 | W4-T7b | **Rol de la invitación no se asigna:** aceptar una invitación crea la membresía, pero ningún consumidor asigna el rol invitado en `Authorization`; sin asignación el claim `role` es el neutro `Viewer` (mínimo privilegio, nunca de plataforma). | **Pendiente** |
| 23/12/2026 | W4-T7b | **Almacenes MFA en memoria:** el desafío MFA y la semilla TOTP pendiente viven en memoria del proceso; con varias instancias en `Staging`/`Production` deben pasar a un almacén distribuido. | **Pendiente en W4-T8** |
| 24/12/2026 | W4-T8 | **PITR local GREEN:** 18 migraciones EXPAND idempotentes; restauración al target excluye la escritura posterior y conserva las 3 entradas previas; `verify-audit-chain` y Crypto-Shredding pasan. Imágenes construidas/escaneadas. Sin proveedor/host ni secretos; Playwright usa un doble local y no certifica Staging real. Production permanece bloqueado; seguir la lista manual del runbook. | **Pendiente externo/manual** |
