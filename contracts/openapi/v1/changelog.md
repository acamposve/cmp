# Changelog de Contratos OpenAPI — CMP

Formato basado en [Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/).
Cada PR que toca contratos actualiza este archivo (Doc 01 §6.1). Los cambios
incompatibles exigen nueva versión (`/api/v2/`, Doc 09 §6.2).

## [1.16.0] — 2026-12-23

### Changed (W4-T6 — Alineación del contrato de sesión con el backend, Doc 16 §3.1)

- **Cookie HttpOnly del refresh token**: `POST /api/v1/auth/login` y
  `POST /api/v1/auth/refresh` emiten la cookie `cmp_refresh`
  (`HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`); `logout` la elimina.
  El cuerpo de `refresh` pasa a ser un fallback para clientes no-navegador.
- **Defensa CSRF** (Doc 16 §3.1 regla 4): `refresh`, `select-context`,
  `switch-context` y `logout` exigen la cabecera `X-Requested-With: CMP-SPA`;
  sin ella responden `403 csrf_origin_rejected`.
- **LoginResponse** (nuevo esquema): `sessionId`, `accessToken`/`refreshToken`/
  `expiresAtUtc` (nulos cuando hay desafío MFA), `mfaRequired`,
  `mfaChallengeType`, `mfaEnrollmentToken` y `memberships[]`
  (`MembershipOption`: companyId, membershipId, role) para el selector
  multi-empresa (Doc 04 §4.2).
- **SelectContextRequest** ahora exige `sessionId` + `companyId` (coincide con
  la implementación real de select/switch-context).
- **LogoutRequest** documentado (`sessionId` obligatorio).

## [1.15.0] — 2026-12-22

### Added (W4-T4 — Módulos Notifications y Administration/Dashboard)

- Endpoints del módulo Notifications (Doc 15 §6.2), con BearerAuth y errores
  RFC 9457:
  - `GET /api/v1/notifications/preferences` — preferencias del CMP Admin
    autenticado (solo tipos operativos); `403` si no es CMP Admin.
  - `PUT /api/v1/notifications/preferences` — actualiza una preferencia
    operativa; los tipos transaccionales son obligatorios y responden `400`
    (Doc 15 §5.1 regla 2); `403` si no es CMP Admin.
  - `GET /api/v1/notifications/history` — historial reciente de notificaciones
    (sin PII en el payload, sanitizador fail-closed); `403`.
- Endpoints del dashboard del módulo Administration (Doc 15 §5.2), todos con
  BearerAuth, exclusivos del CMP Admin, SOLO LECTURA y con contadores enteros
  (cero importes, constitution §2.2):
  - `GET /api/v1/administration/dashboard` — resumen con 14 contadores enteros
    (empresas, facturas, suscripciones, licencias, módulos, usuarios, cupos,
    integraciones y eventos); `403` si no es CMP Admin.
  - `GET /api/v1/administration/events-distribution` — entregados 24 h,
    pendientes y Dead Letter (Doc 10).
  - `GET /api/v1/administration/worker-health` — instancias del Worker activas
    por latido (Doc 15 §2.3).
- Esquemas: `NotificationPreferenceResponse`,
  `UpdateNotificationPreferenceRequest`, `NotificationMessageResponse`,
  `DashboardSummaryResponse` (invariante de contadores enteros),
  `EventDistributionResponse` y `WorkerHealthResponse`.

## [1.14.0] — 2026-12-22

### Added (W4-T3 — Módulo SecurityIncidents y Detección de Anomalías)

- Endpoints del módulo SecurityIncidents (Doc 14 §5.2), todos con BearerAuth,
  exclusivos del CMP Admin y con errores RFC 9457 con `code` estable:
  - `GET /api/v1/security-incidents` — cola de incidentes con filtros
    (estado, severidad, empresa, límite); `403` si no es CMP Admin.
  - `GET /api/v1/security-incidents/{id}` — incidente con cronología
    append-only, acciones y evidencias; `404` si no existe.
  - `POST /api/v1/security-incidents` — apertura manual; título SIN PII ni
    secretos (sanitizador fail-closed, Doc 11 §3.1); `400`/`403`.
  - `POST /api/v1/security-incidents/{id}/assign` — asignación de responsable;
    `400`/`404`/`409`.
  - `POST /api/v1/security-incidents/{id}/start-investigation` — exige
    responsable asignado (Doc 14 §4.2 regla 3); `400`/`404`/`409`.
  - `POST /api/v1/security-incidents/{id}/start-mitigation` — acción de
    contención acotada registrada (Doc 14 §3.4); `400`/`404`/`409`.
  - `POST /api/v1/security-incidents/{id}/resolve` — resolución verificada;
    `400`/`404`/`409`.
  - `POST /api/v1/security-incidents/{id}/close` — post-mortem obligatorio
    (constitution §18); `400` sin post-mortem; `404`/`409`.
  - `POST /api/v1/security-incidents/{id}/timeline` — entrada append-only;
    `400`/`404`.
  - `POST /api/v1/security-incidents/{id}/evidence` — evidencia documental
    (IncidentEvidence, Doc 12 §4.3); `400`/`404`.
- Esquemas nuevos: `SecurityIncidentResponse`, `IncidentTimelineEntryResponse`,
  `OpenIncidentRequest`, `AssignIncidentRequest`, `IncidentActionRequest`,
  `CloseIncidentRequest`, `AddTimelineEntryRequest`, `AttachEvidenceRequest`.
- Nota normativa: los incidentes se conservan de forma PERMANENTE
  (constitution §18.1) y se diferencian estructuralmente de los errores
  operativos de integración (`cmp_events.dead_letter_messages`, Doc 10 §5.5).
  La respuesta automatizada acota el radio de impacto a sesión/credencial/actor
  y JAMÁS suspende empresas (constitution §17.4).

## [1.13.0] — 2026-12-21

### Added (W4-T2 — Orquestación de Crypto-Shredding y Bloqueos Legales)

- Endpoints del registro de bloqueos legales y evidencias de shredding
  (Doc 13 §4-5), todos con BearerAuth, exclusivos del Privacy Administrator
  y con errores RFC 9457 con `code` estable:
  - `GET /api/v1/privacy/legal-holds` — cola global de bloqueos legales
    (vigentes y liberados); `403` si no es Privacy Admin.
  - `POST /api/v1/privacy/legal-holds` — colocación de bloqueo (litigio,
    obligación fiscal, evidencias de incidente, representante único); motivo
    SIN PII (sanitizador fail-closed, Doc 11 §3.1); `400`/`403`.
  - `POST /api/v1/privacy/legal-holds/{id}/release` — liberación; la fila se
    conserva como evidencia de la retención (constitution §16.2); `404`/`409`.
  - `GET /api/v1/privacy/shredding-executions` — evidencia técnica append-only
    de ejecuciones de Crypto-Shredding con verificación de irrecuperabilidad
    (Doc 13 §4.1 paso 5, §4.3 regla 4).
- Esquemas nuevos: `LegalHoldResponse`, `PlaceLegalHoldRequest`,
  `ShreddingExecutionResponse`.
- Nota normativa: el bloqueo legal por representante único se consulta
  automáticamente a Identity (Doc 04 §2.2); la verificación de irrecuperabilidad
  es fail-closed — la solicitud solo se completa si Identity confirma claves
  inexistentes tras el shredding.

## [1.12.0] — 2026-12-21

### Added (W4-T1 — Módulo Privacy: Consentimientos y Solicitudes ARCO/GDPR)

- Endpoints del módulo Privacy (Doc 13 §5.2), todos con BearerAuth y errores
  RFC 9457 con `code` estable:
  - `GET /api/v1/privacy/consents` — consentimientos del titular autenticado
    (vigentes e históricos); `401` sin identidad.
  - `POST /api/v1/privacy/consents` — otorgamiento con finalidad, base jurídica
    y versión exacta del texto; `400` validación y `409` finalidad ya vigente.
  - `POST /api/v1/privacy/consents/{id}/revoke` — revocación (constitution §16.2):
    agrega la transición `Revoked` al historial append-only; el registro de
    otorgamiento y su evidencia permanecen intactos; `404` y `409` ya revocado.
  - `GET /api/v1/privacy/consents/{id}/history` — historial append-only de
    transiciones (Granted/Revoked/Renewed).
  - `POST /api/v1/privacy/requests` — presentación de solicitud ARCO/GDPR
    (autoservicio): `201` + `RequestId` + `DueAt` (plazo legal 30 días).
  - `GET /api/v1/privacy/requests` — cola de solicitudes: titular (propias),
    Company Admin (su empresa, RLS) o Privacy Admin (global auditada).
  - `GET /api/v1/privacy/requests/{id}` — solicitud con historial completo;
    `403` RLS y `404` anti-enumeración.
  - `POST /api/v1/privacy/requests/{id}/assign` — asignación de responsable;
    `403`/`409`.
  - `POST /api/v1/privacy/requests/{id}/start-review` — Submitted → InReview;
    `409` transición inválida.
  - `POST /api/v1/privacy/requests/{id}/approve-erasure` — SOLO Privacy
    Administrator: valida bloqueos legales (→ `PendingApproval`) y ejecuta el
    Crypto-Shredding con Identity (irreversible); la cadena de auditoría queda
    100 % intacta (Doc 11 §3.2).
  - `POST /api/v1/privacy/requests/{id}/complete` — resolución con notas SIN PII
    (sanitizador fail-closed, Doc 11 §3.1); `400` con PII detectada.
  - `POST /api/v1/privacy/requests/{id}/reject` — rechazo con motivo obligatorio;
    `400` sin motivo y `409` ya resuelta.
- Esquemas nuevos: `ConsentResponse`, `GrantConsentRequest`,
  `RevokeConsentRequest`, `ConsentTransitionResponse`,
  `SubmitDataSubjectRequestRequest`, `DataSubjectRequestResponse`,
  `DataSubjectRequestDetail`, `RequestTransitionResponse`,
  `AssignDataSubjectRequestRequest`, `ResolveDataSubjectRequestRequest`.
- Nota normativa: la revocación de consentimientos y la eliminación de titulares
  jamás eliminan la evidencia histórica (constitution §16.2); solo se anonimizan
  por referencia al UUID v7 (constitution §14).

## [1.11.0] — 2026-12-20

### Added (W3-T8 — Contratos OpenAPI Completos de Waves 1–3)

- Endpoints ya implementados y ahora documentados:
  - `POST /api/v1/users` — registro de usuario global (público) con
    `RegisterUserRequest` / `RegisterUserResponse`; `400` validación y `409` email
    duplicado.
  - `GET /api/v1/products/by-code/{code}` — producto por código canónico;
    `ProductSummary`, `400` código inválido y `404`.
  - `POST /api/v1/subscriptions/suspend-delinquency` — suspensión administrativa
    por mora confirmada (CMP Admin Full).
  - `POST /api/v1/subscriptions/reactivate` — reactivación de suscripciones
    suspendidas por mora sin extender cobertura (CMP Admin Full).
  - `POST /api/v1/integrations/capabilities/verify` — verificación técnica del
    enforcement M2M; exige la capacidad `cmp-portal.module-requests.create`
    (`401 m2m_required` / `403 capability_not_approved`).
- Sondas de salud implementadas conforme a Doc 15 §2.3:
  - `GET /health/live` — proceso vivo, sin dependencias.
  - `GET /health/ready` — PostgreSQL, Object Storage y Secret Manager con timeout
    corto; `503` RFC 9457 `health.unhealthy` sin exponer detalles de infraestructura.
  - `GET /health` — alias heredado de liveness, marcado `deprecated`.
- Esquemas nuevos: `HealthStatusResponse`, `RegisterUserRequest`,
  `RegisterUserResponse`, `SuspendSubscriptionsForDelinquencyRequest`,
  `ReactivateSubscriptionsRequest` y `CapabilityVerificationResponse`.
- Cobertura de contrato: todos los endpoints `Map*` de Waves 1–3 tienen ahora su
  operación en `cmp-api.v1.yaml`; el cliente TypeScript se regeneró.

## [1.10.0] — 2026-12-18

### Added (W3-T7 — Endpoint Sync Digest y Gobernanza RFC 9457, Doc 09 §5–6)

- `GET /api/v1/companies/{id}/sync-digest?productId=...` — digest SHA-256 determinista
  del estado autoritativo de la empresa para el producto (Doc 09 §5). Requiere
  Modo 2 M2M con la capacidad `integrations.sync-digest.read`; el `productId` de la
  credencial debe coincidir (`403`) y la empresa debe estar en el alcance del
  producto (`404` anti-enumeración).
- ETag débil `W/"sha256:..."` e `If-None-Match` → `304 Not Modified` sin cuerpo.
- `stateEpoch` monótono persistido por `(company_id, product_id)` y hash calculado
  sobre el estado canónico (empresa, licencias/activas, suscripciones, cupo y
  epoch de permisos efectivos).
- Esquema nuevo: `CompanySyncDigest`.
- Endurecimiento de la gobernanza de errores: correlación end-to-end con
  `X-Correlation-Id`, `application/problem+json` para errores de dominio y
  excepciones no controladas, y códigos estables para respuestas vacías.

## [1.9.0] — 2026-12-17

### Added (W3-T6 — Módulo Integrations: Credenciales M2M y Rotación, Doc 09 §2–4)

- Gestión de credenciales M2M (CMP Admin Full, Doc 09 §6.5):
  - `GET /api/v1/integrations/credentials` — listado de metadatos (jamás `secret_hash`).
  - `POST /api/v1/integrations/credentials` — creación con secreto CSPRNG 256 bits
    (Base64Url) de visualización única + hash de verificación (8 chars SHA-256);
    `409` por ClientId duplicado.
  - `POST /api/v1/integrations/credentials/{id}/rotate` — rotación sin downtime:
    mismo `ClientId` estable, nuevo secreto activo de inmediato y secreto anterior
    válido hasta la ventana de gracia (`graceHours`, por defecto 72 h; hasta dos
    secretos activos simultáneos, Doc 09 §3.3).
  - `POST /api/v1/integrations/credentials/{id}/revoke` — revocación inmediata de
    ambos secretos sin respetar la ventana de gracia (motivo obligatorio).
- `POST /api/v1/integrations/token` — intercambio `Authorization: Basic`
  (ClientId/ClientSecret) por token M2M opaco de 10 min (Modo 2, Doc 09 §4.2).
- `GET /api/v1/integrations/capabilities` — techo de capacidades M2M por producto
  (CMP Admin Full: todas; producto satélite M2M: solo las propias).
- Esquemas nuevos: `CreateM2mCredentialRequest`, `RotateM2mCredentialRequest`,
  `RevokeM2mCredentialRequest`, `M2mCredentialSummary`,
  `M2mCredentialSecretReveal`, `M2mTokenResponse`,
  `ProductCapabilityApprovalResponse`.
- Nota: la migración `cmp_integrations` amplía el DDL canónico de Doc 02 §3.9ter
  con `rotated_secret_hash`, `grace_rotation_ends_at` y el estado `Rotated`
  (ampliación ya descrita en Doc 09 §2.1; Doc 02 se revisará aparte).

## [1.8.0] — 2026-12-16

### Added (W3-T5 — Motor de Estado Comercial y Política de Mora, Doc 08 §5–7)

- Estado comercial de solo lectura: `GET /api/v1/companies/{id}/commercial-status`
  (CMP Admin; Company Administrator de la propia empresa; `404` anti-enumeración).
  Jerarquía determinista `EnMora > Pendiente > AlDia > SinActividad` (Doc 08 §5.1),
  con día comercial en la Zona Horaria Comercial Oficial y persistencia UTC.
- Esquema nuevo: `CommercialStatus` (`companyId`, `status`,
  `overdueUnpaidInvoices`, `pendingNotDueInvoices`).
- Eventos nuevos en `contracts/events/v1/`: `CompanyDelinquencyTriggered`,
  `CompanyDelinquencyResolved`, `CompanyDelinquencyThresholdExceeded` y
  `CompanyDelinquencyRegularized`.

## [1.7.0] — 2026-12-09

### Added (W3-T2 — Módulos Subscriptions y Licenses: Ciclo de Vida, Signed License Leases 72 h y Push Revocation, Doc 07)

- Suscripciones (constitution §8, Doc 07 §2.1): `POST /api/v1/subscriptions`
  (contratación directa, CMP Admin; valida producto Active y capacidades
  `Approved` del catálogo — `400` si alguna no lo está), `GET /api/v1/subscriptions`
  (propias para Company Administrator; todas para CMP Admin), `GET /api/v1/subscriptions/{id}`
  (RLS: `404` cross-tenant), `PUT /api/v1/subscriptions/{id}/scope` (cupo, módulos
  y capacidades contratadas), `POST /api/v1/subscriptions/{id}/renew` (renovación
  de período pagado, constitution §8.3) y `POST /api/v1/subscriptions/{id}/cancel`
  (exclusiva de CMP Admin, constitution §8.4; respeta el período ya pagado).
  Invariante crítico (Doc 07 §2.2): el vencimiento del período jamás suspende
  automáticamente la suscripción ni revoca licencias; la suspensión ocurre solo
  por mora confirmada (`SuspendForDelinquency`) o cancelación explícita.
- Licencias (constitution §8.2, Doc 07 §2.2): `GET /api/v1/licenses`,
  `POST /api/v1/licenses/{id}/revoke` (revocación definitiva, CMP Admin).
- Signed License Lease ES256 (constitution §11.7, Doc 07 §5): `POST /api/v1/licenses/lease`
  (JWS compacto ES256 con TTL exacto de 72 h, kid verificable en el JWKS; `403`
  inmediato si la suscripción o la licencia no están `Active` — Doc 07 §4.3) y
  `GET /api/v1/licenses/status` (estado de licencia para el producto satélite, M2M).
- Esquemas nuevos: `SubscriptionSummary`, `RegisterSubscriptionRequest`,
  `UpdateSubscriptionScopeRequest`, `RenewSubscriptionRequest`,
  `SubscriptionTransitionRequest`, `LicenseSummary`, `LicenseTransitionRequest`,
  `LeaseRequest`, `SignedLicenseLease`.

## [1.6.0] — 2026-12-09

### Added (W3-T1 — Módulos Products y Modules: Catálogo, Capacidades y Aprobación Explícita, Doc 06)

- Catálogo de productos (Doc 06 §5.2): `GET /api/v1/products` (lectura pública
  autenticada, catálogo global), `POST /api/v1/products` (CMP Admin Full, `409`
  código duplicado), `GET /api/v1/products/{id}`, `PUT /api/v1/products/{id}`,
  `POST /api/v1/products/{id}/deprecate` y `POST /api/v1/products/{id}/retire`
  (retiro comercial irreversible con motivo obligatorio; respeta derechos adquiridos).
- Catálogo de módulos (Doc 06 §5.2): `GET/POST /api/v1/products/{productId}/modules`,
  `PUT /api/v1/modules/{id}`, `POST /api/v1/modules/{id}/deprecate` y
  `POST /api/v1/modules/{id}/retire` (un módulo core activo no se retira sin retirar
  el producto — `409`).
- Gobernanza de capacidades (Doc 06 §4): `GET/POST /api/v1/products/{productId}/capabilities`
  (registro administrativo o propuesta M2M; toda capacidad nace `PendingApproval`),
  `POST /api/v1/capabilities/{id}/approve` (solo CMP Admin, auditable) y
  `POST /api/v1/capabilities/{id}/reject` (motivo obligatorio, auditable).
- Esquemas nuevos: `ProductSummary`, `RegisterProductRequest`, `UpdateProductRequest`,
  `CatalogTransitionRequest`, `ModuleSummary`, `RegisterProductModuleRequest`,
  `UpdateProductModuleRequest`, `CapabilitySummary`, `RegisterCapabilityRequest`,
  `CapabilityReviewRequest`, `CapabilityReviewReasonRequest`.

## [1.5.0] — 2026-12-09

### Added (W2-T5 — Módulo Documents: S3/MinIO, Pipeline PDF, Proxy Autenticado y Cuotas, Doc 12)

- Ingesta de documentos PDF (Doc 12 §3, §5.2): `POST /api/v1/documents`
  (multipart/form-data) con pipeline multicapa — límite estricto 10 MB (`413`),
  extensión/MIME/firma mágica `%PDF-` (`400`/`415`), estructura `%%EOF`/`startxref`,
  bloqueo de contenido activo (`/JS`, `/JavaScript`, `/OpenAction`, `/Launch`, `/AA`,
  `/EmbeddedFile`) y SHA-256 en streaming.
- Proxy autenticado (Doc 12 §4.1): `GET /api/v1/documents/{id}/content` (stream inline
  para el visualizador, `Cache-Control: private, no-store`) y
  `GET /api/v1/documents/{id}/download` (attachment); verificación SHA-256 en cada
  entrega — divergencia → `409 integrity_violation`.
- Metadatos (RLS; fuera de contexto → 404): `GET /api/v1/documents/{id}`.
- Archivo lógico permanente (constitution §13.6): `DELETE /api/v1/documents/{id}`.
- Eliminación física (Doc 12 §4.3): `POST /api/v1/documents/{id}/physical-delete` —
  CMP Admin Full + step-up MFA + motivo obligatorio; `409 protected_document_type`
  para `InvoiceOriginal` (conservación permanente, constitution §13.6).
- Cuotas (Doc 12 §4.4, constitution §19.5): `GET /api/v1/documents/quota/{companyId}`.
- Esquemas nuevos: `DocumentMetadata`, `UploadDocumentResult`,
  `PhysicalDeleteRequest`, `StorageQuotaUsage`.

## [1.4.0] — 2026-12-08

### Added (W2-T2 — Módulo Events: Transactional Outbox, Webhooks HMAC-SHA256, Dead Letter y Sync Digest, Doc 10)

- Administración de suscripciones webhook (Doc 10 §7.2, CMP Admin; el secreto HMAC
  se muestra UNA sola vez, Doc 10 §7.2): `GET/POST /api/v1/webhooks/subscriptions`,
  `POST /api/v1/webhooks/subscriptions/{id}/rotate-secret` (rotación sin downtime,
  ventana de gracia 24 h), `DELETE /api/v1/webhooks/subscriptions/{id}`.
- Dead Letter (Doc 10 §5.5): `GET /api/v1/events/dead-letter`,
  `POST /api/v1/events/dead-letter/{deliveryId}/reprocess` (conserva el eventId,
  idempotencia intacta) y `POST /api/v1/events/dead-letter/reprocess-batch`.
- Reconciliación pull M2M (Doc 10 §6.4, Doc 09 §5): `GET /api/v1/sync/digest` —
  eventos recientes por empresa y rango temporal, sin PII.
- Esquemas nuevos: `WebhookSubscription`, `CreateWebhookSubscriptionRequest`,
  `WebhookSecretReveal`, `DeadLetterDelivery`, `SyncDigest`, `SyncDigestEvent`.
- Los webhooks salientes se firman HMAC-SHA256 (`X-CMP-Signature: sha256=<hex>`
  sobre `timestamp.eventId.schemaVersion.rawBody`) con cabeceras `X-CMP-*`
  obligatorias y anti-replay ±5 min (Doc 10 §5.1).

## [1.3.0] — 2026-12-08

### Added (W2-T1 — Módulo Audit: cadena criptográfica inmutable, Doc 11)

- Consulta de auditoría (Doc 11 §6.3, solo CMP Admin, acceso auto-auditado Doc 11 §5):
  `GET /api/v1/audit/entries` (paginada, filtros por empresa/categoría/actor/entidad/rango)
  y `GET /api/v1/audit/entries/{id}`.
- Verificación de la cadena criptográfica bajo demanda (runbook de incidentes):
  `POST /api/v1/audit/verify-chain` — recalcula cada `EntryHash` con la serialización
  canónica (Doc 11 §2.3) y devuelve el primer bloque inválido, si existe.
- Esquemas nuevos: `AuditCategory`, `AuditActorType`, `AuditOrigin`, `AuditEntry`,
  `AuditQueryResult`, `ChainVerificationResult`, `VerifyChainRequest`.
- Sin PII en ningún registro (Doc 11 §3.1: sanitizador fail-closed); las personas se
  referencian solo por UUID v7 (compatibilidad con Crypto-Shredding, Doc 11 §3.2).

## [1.2.0] — 2026-12-08

### Added (W1-T5 — Módulo Authorization: RBAC + PBAC, Deny-overrides y techo del plan)

- Gestión de roles (Doc 05 §5.2): `GET /api/v1/roles` (estándar + personalizados),
  `POST /api/v1/roles` (valida techo de capacidades contratadas),
  `PUT /api/v1/roles/{id}`, `DELETE /api/v1/roles/{id}` (409 si tiene asignaciones).
- Asignación de rol principal por producto (Doc 05 §7.4):
  `PUT /api/v1/memberships/{id}/roles` — un rol por producto por membresía.
- Overrides de permisos individuales (Doc 05 §7.5):
  `POST /api/v1/memberships/{id}/permissions/overrides` (Allow/Deny, temporal o
  permanente) y `DELETE /api/v1/memberships/{id}/permissions/overrides/{overrideId}`.
- Permisos efectivos (Doc 05 §2.2): `GET /api/v1/memberships/{id}/effective-permissions`
  — fórmula determinista con Deny-overrides y techo del plan.
- Esquemas nuevos: `RoleSummary`, `CreateRoleRequest`, `RoleCreated`,
  `UpdateRoleRequest`, `AssignRoleRequest`, `AddOverrideRequest`,
  `OverrideCreated`, `EffectivePermissions`.
- Aislamiento: recursos de otra empresa responden `404` (anti-enumeración,
  Doc 05 §5.2); todo cambio de rol/override emite `UserRoleChanged` (Doc 10 §3.2).

## [1.1.0] — 2026-12-07

### Added (W1-T4 — Identity Parte 2: Autenticación, MFA, JWT ES256/JWKS, Invitaciones)

- Endpoints MFA (Doc 04 §6.4): `POST /api/v1/auth/mfa/verify` y
  `POST /api/v1/auth/mfa/enroll` (TOTP RFC 6238, WebAuthn, EmailCode).
- Recuperación de contraseña (Doc 04 §5.2): `POST /api/v1/auth/password-recovery`
  (respuesta neutra 202) y `POST /api/v1/auth/password-reset` (revoca todas las
  sesiones activas).
- Login de emergencia break-glass (Doc 04 §4.4): `POST /api/v1/auth/break-glass`
  con secreto dual ensamblado en memoria; alerta crítica y rotación obligatoria.
- Invitaciones con cupo de usuarios (Doc 04 §5.1, Doc 07 §6.1):
  `POST /api/v1/invitations`, `POST /api/v1/invitations/accept`,
  `DELETE /api/v1/invitations/{id}`.
- Gestión de sesiones (Doc 04 §4.3): `GET /api/v1/sessions`,
  `DELETE /api/v1/sessions/{id}`.
- JWKS público: `GET /.well-known/jwks.json` (claves ES256 vigentes, RFC 7517).
- Esquemas nuevos: `ContextTokenResponse`, `VerifyMfaRequest`, `EnrollMfaRequest`,
  `EnrollMfaResponse`, `PasswordRecoveryRequest`, `ResetPasswordRequest`,
  `BreakGlassRequest`, `CreateInvitationRequest`, `InvitationResponse`,
  `AcceptInvitationRequest`, `AcceptInvitationResponse`, `SessionInfo`.

## [1.0.0] — 2026-12-07

### Added (línea base)

- Especificación raíz OpenAPI 3.1.0 de `/api/v1/` (`cmp-api.v1.yaml`).
- Metadatos, servidores y etiquetas por dominio (`Health`, `Auth`).
- Esquemas de seguridad del modelo dual (Doc 09 §4):
  - `BearerAuth` — JWT contextual de usuario humano (Modo 1).
  - `M2mBasicAuth` — `client_id:client_secret` vía Basic (Modo 2).
  - `M2mBearerAuth` — token M2M opaco de 10 min (Modo 2).
  - `UserContextHeader` — `X-CMP-User-Context: Bearer <jwt_contextual>` (Modo 3 dual).
- Estándar de errores RFC 9457: `ProblemDetails` con `correlationId` obligatorio
  y `code` estable; cabecera `X-Correlation-Id` en toda respuesta (Doc 09 §6.3).
- Endpoints de salud: `GET /health/live`, `GET /health/ready`.
- Endpoints de identidad base (Doc 04 §4): `POST /api/v1/auth/login`,
  `/select-context`, `/switch-context`, `/refresh`, `/logout`.

### Reglas de gobernanza

- Contrato primero: el código se ajusta al contrato, no al revés (constitution §21.4).
- Solo cambios aditivos dentro de `v1`; renombrar/eliminar campos, hacer obligatorio
  un campo opcional o cambiar tipos/semántica de errores exige `v2`.
- Validación de estructura OpenAPI y JSON Schema en `Cmp.ContractTests`; `scripts/validate-contracts.sh`
  ejecuta la suite y Spectral cuando está instalado en el runner.
- La línea base `v1.0.0` no tiene una versión anterior para comparar con `oasdiff`;
  la compatibilidad de cambios posteriores se comprobará contra la última versión publicada
  cuando se configure `OASDIFF_BASE_SPEC` y esté instalado `oasdiff`.

## [1.1.0] — 2026-12-07 (W1-T1)

### Añadido
- Endpoints del módulo Companies (Doc 03 §5.1):
  - `POST /api/v1/companies` — registro (CMP Admin), 201 + Location; 409 por TaxIdentification duplicada.
  - `GET /api/v1/companies` — listado paginado global (CMP Admin, bypass auditado).
  - `GET /api/v1/companies/{id}` — 404 anti-enumeración fuera de contexto.
  - `PUT /api/v1/companies/{id}` — actualización de perfil (prohibida en Deactivated).
  - `POST /api/v1/companies/{id}/deactivate` — baja lógica con motivo obligatorio.
  - `POST /api/v1/companies/{id}/administrative-reactivation` — reactivación excepcional auditada.
- Esquemas: `RegisterCompanyRequest`, `UpdateCompanyRequest`, `CompanyResponse`, `DeactivateCompanyRequest`, `AdministrativeReactivationRequest`.
- Nota normativa: `SuspendCompanyForDelinquency` y `ReactivateFromDelinquency` NO tienen endpoint HTTP (solo Worker, Doc 03 §5.1).
