# CMP — Modelo de Datos y Relaciones

**Especificación de Arquitectura N.º 02**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado - Línea base cerrada para diseño detallado) y `docs/architecture/01-general-architecture-and-monorepo.md` (Aprobado)
**Estado:** Aprobado
**Alcance:** Punto 2 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Diagrama Entidad-Relación (ERD)
3. Convenciones transversales del modelo
4. Definición detallada de tablas por esquema (DDL)
5. Reglas de integridad, índices críticos y estrategia de migraciones
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento define el diseño relacional completo en PostgreSQL para los 16 esquemas `cmp_*` de CMP, conforme a la constitución v0.2.1 y al Documento 01 (Aprobado). Cubre:

- Diagrama Entidad-Relación de los dominios principales.
- DDL SQL PostgreSQL de las tablas núcleo por esquema.
- Reglas de integridad, índices críticos y estrategia de migraciones.

Este documento **no** define: tablas de soporte secundarias (p. ej. catálogos internos de `Administration` o `Notifications`), procedimientos almacenados de negocio, ni la configuración de réplicas/HA, que se especificarán en los documentos 03–17.

### 1.1. Reglas transversales del modelo

| # | Regla | Origen normativo |
|---|---|---|
| D1 | Toda clave primaria es `uuid` (UUID v7 generado por aplicación, nunca por la BD) | Sección 24.1 |
| R2 | Toda tabla multi-tenant incluye `company_id uuid NOT NULL` con índice líder `(company_id, ...)` y RLS `ENABLE` + `FORCE` | Sección 4.2 |
| R3 | Todos los timestamps son `timestamptz` en UTC estricto | Sección 23.5 |
| R4 | Sin `BYTEA` para documentos; solo metadatos + `sha256_hash` | Sección 13.1 |
| R5 | Auditoría append-only con `previous_hash`/`entry_hash`, sin PII directa | Sección 14 |
| R6 | Sin importes, monedas ni métodos de pago en facturas | Sección 2.2, 9.3 |
| R7 | Períodos de cobertura explícitos en suscripciones e ítems de factura | Secciones 8.1, 9.1 |
| R8 | No existen FKs físicas cruzadas entre esquemas de distintos módulos; solo referencias lógicas por UUID v7 | Doc 01, Sección 4.2 |
| R9 | FKs estrictas dentro del mismo esquema | Doc 01, Sección 5.1 |
| R10 | PII en `cmp_identity` cifrada con claves desacopladas (Crypto-Shredding) | Sección 14, 16.2 |

---

## 2. Diagrama Entidad-Relación (ERD)

### 2.1. Regla de referencias entre esquemas

- **Dentro del mismo esquema:** FKs físicas estrictas (`REFERENCES ... ON DELETE ...`).
- **Entre esquemas de distintos módulos:** referencias lógicas por UUID v7 (`company_id`, `user_id`, `subscription_id`, ...), **sin FK física**, para preservar la independencia modular (Doc 01, Sección 4.2). La integridad referencial lógica se garantiza a nivel de aplicación y se verifica con pruebas de integración.

En el diagrama, las relaciones lógicas se marcan con `..` (línea punteada) y las físicas con `--` (línea sólida).

```mermaid
erDiagram
    %% ===== cmp_companies =====
    COMPANIES ||--o{ COMPANY_MEMBERSHIPS : "FK interna (company_id)"

    %% ===== cmp_identity =====
    USERS ||--o{ USER_MFA_FACTORS : "FK interna"
    USERS ||--o{ USER_SESSIONS : "FK interna"
    USER_SESSIONS ||--o{ REFRESH_TOKENS : "FK interna"
    USERS ||--o{ INVITATIONS : "FK interna (invitado)"
    COMPANY_MEMBERSHIPS }o..|| COMPANIES : "logica: company_id"
    COMPANY_MEMBERSHIPS }o..|| USERS : "logica: user_id"

    %% ===== cmp_products / cmp_modules =====
    PRODUCTS ||--o{ MODULES : "FK interna (product_id)"

    %% ===== cmp_subscriptions =====
    SUBSCRIPTIONS ||--o{ LICENSES : "logica: subscription_id"
    SUBSCRIPTIONS }o..|| COMPANIES : "logica: company_id"
    SUBSCRIPTIONS }o..|| MODULES : "logica: module_id"

    %% ===== cmp_billing =====
    INVOICES ||--o{ INVOICE_ITEMS : "FK interna (invoice_id)"
    INVOICES ||--o{ INVOICE_REPLACEMENTS : "FK interna"
    INVOICE_ITEMS }o..|| SUBSCRIPTIONS : "logica: subscription_id"
    INVOICES }o..|| COMPANIES : "logica: company_id"

    %% ===== cmp_licenses =====
    LICENSES }o..|| SUBSCRIPTIONS : "logica: subscription_id"
    SIGNED_LICENSE_LEASES }o..|| LICENSES : "logica: license_id"
    MODULE_REQUESTS }o..|| COMPANIES : "logica: company_id"

    %% ===== cmp_events =====
    OUTBOX_MESSAGES ||--o{ WEBHOOK_DELIVERIES : "FK interna"
    WEBHOOK_ENDPOINTS ||--o{ WEBHOOK_DELIVERIES : "FK interna"

    %% ===== cmp_documents =====
    DOCUMENT_METADATA }o..|| COMPANIES : "logica: company_id"

    %% ===== cmp_audit / cmp_privacy / cmp_security_incidents =====
    AUDIT_ENTRIES }o..|| COMPANIES : "logica: company_id (opcional)"
    CONSENTS }o..|| USERS : "logica: user_id"
    PRIVACY_REQUESTS }o..|| USERS : "logica: user_id"
    SECURITY_INCIDENTS }o..|| COMPANIES : "logica: company_id (opcional)"
```

> Nota: el ERD muestra las entidades núcleo. Las tablas de soporte (p. ej. `webhook_endpoints`, `dead_letter_messages`, `user_mfa_factors`) se detallan en el DDL de la Sección 3.

---

## 3. Definición detallada de tablas por esquema

Convenciones aplicadas a todo el DDL:

- `id uuid PRIMARY KEY` — UUID v7 generado por la aplicación (Sección 24.1).
- `created_at` / `updated_at` `timestamptz NOT NULL DEFAULT now()` — UTC estricto.
- Toda tabla multi-tenant: `company_id uuid NOT NULL`, índice líder `(company_id, ...)`, RLS `ENABLE` + `FORCE`.
- Las políticas RLS siguen el patrón del Doc 01 (Sección 5.6): `NULLIF(current_setting('app.current_company_id', true), '')::uuid` con bypass auditado.
- Por brevedad, el bloque RLS estándar se abrevia como `-- [RLS]` y se define una única vez en la Sección 3.8.



### 3.1. Esquema `cmp_companies`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_companies;

CREATE TABLE cmp_companies.companies (
    id                      uuid PRIMARY KEY,                       -- UUID v7 (app)
    legal_name              text NOT NULL,
    trade_name              text NOT NULL,
    tax_identification      text NOT NULL,
    country_code            char(2) NOT NULL,                       -- ISO 3166-1 alpha-2
    international_address   text NOT NULL,
    phone_e164              text NOT NULL,                          -- código de país incluido
    contact_email           text NOT NULL,
    status                  text NOT NULL CHECK (status IN ('Active','Suspended','Deactivated')),
    registered_at           timestamptz NOT NULL DEFAULT now(),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX ux_companies_tax_identification ON cmp_companies.companies (tax_identification);
```

`companies` es una tabla **global** (no multi-tenant: la empresa es el propio tenant). No lleva RLS por `CompanyId`; su acceso se controla por roles de BD y permisos de aplicación.

### 3.2. Esquema `cmp_identity`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_identity;

-- Principal de Identidad Global (Sección 6.2 de la constitución).
-- PII desacoplada para Crypto-Shredding (Sección 14): email y datos personales
-- se almacenan cifrados con claves individuales por usuario; la columna *_key_id
-- referencia la clave de cifrado en el Secret Manager. Destruir la clave = anonimizar.
CREATE TABLE cmp_identity.users (
    id                      uuid PRIMARY KEY,                       -- UserId global (UUID v7)
    email_ciphertext        bytea NOT NULL,                         -- PII cifrada (clave individual)
    email_key_id            text NOT NULL,                          -- referencia a clave de cifrado
    email_hash              bytea NOT NULL,                         -- HMAC determinista para unicidad/búsqueda
    password_hash           text NOT NULL,                          -- hashing seguro, no reversible
    display_name_ciphertext bytea,                                  -- PII cifrada (opcional)
    display_name_key_id     text,
    status                  text NOT NULL CHECK (status IN ('Active','Deactivated')),
    mfa_enrollment_state    text NOT NULL DEFAULT 'None'
                            CHECK (mfa_enrollment_state IN ('None','Partial','Complete')),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX ux_users_email_hash ON cmp_identity.users (email_hash);

CREATE TABLE cmp_identity.user_mfa_factors (
    id                      uuid PRIMARY KEY,
    user_id                 uuid NOT NULL REFERENCES cmp_identity.users(id) ON DELETE CASCADE,
    factor_type             text NOT NULL CHECK (factor_type IN ('Totp','WebAuthn','EmailCode')),
    label                   text,
    secret_ciphertext       bytea,                                  -- TOTP seed cifrado
    credential_id           text,                                   -- WebAuthn credential id
    public_key              text,                                   -- WebAuthn
    is_default              boolean NOT NULL DEFAULT false,
    created_at              timestamptz NOT NULL DEFAULT now(),
    last_used_at            timestamptz,
    UNIQUE (user_id, factor_type, label)
);

CREATE INDEX ix_user_mfa_factors_user_id ON cmp_identity.user_mfa_factors (user_id);

-- Membresía por empresa (Sección 6.2): vincula UserId global con cada Company.
CREATE TABLE cmp_identity.company_memberships (
    id                      uuid PRIMARY KEY,
    user_id                 uuid NOT NULL REFERENCES cmp_identity.users(id) ON DELETE CASCADE,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    status                  text NOT NULL CHECK (status IN ('Active','Suspended','Revoked')),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    UNIQUE (user_id, company_id)
);

CREATE INDEX ix_company_memberships_company ON cmp_identity.company_memberships (company_id);

-- Sesión base: pertenece al Principal de Identidad Global (Sección 6.3).
CREATE TABLE cmp_identity.user_sessions (
    id                      uuid PRIMARY KEY,
    user_id                 uuid NOT NULL REFERENCES cmp_identity.users(id) ON DELETE CASCADE,
    created_at              timestamptz NOT NULL DEFAULT now(),
    last_seen_at            timestamptz NOT NULL DEFAULT now(),
    expires_at              timestamptz NOT NULL,
    revoked_at              timestamptz,
    revoked_reason          text,
    origin                  text NOT NULL,                          -- ip, user-agent, origen
    is_active               boolean NOT NULL DEFAULT true
);

CREATE INDEX ix_user_sessions_user_active ON cmp_identity.user_sessions (user_id) WHERE is_active;

CREATE TABLE cmp_identity.refresh_tokens (
    id                      uuid PRIMARY KEY,
    session_id              uuid NOT NULL REFERENCES cmp_identity.user_sessions(id) ON DELETE CASCADE,
    token_hash              bytea NOT NULL,                         -- hash seguro, nunca el token en claro
    expires_at              timestamptz NOT NULL,
    revoked_at              timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX ux_refresh_tokens_token_hash ON cmp_identity.refresh_tokens (token_hash);

-- Invitaciones (Sección 7.1): crean CompanyMembership si existe identidad global.
CREATE TABLE cmp_identity.invitations (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    email_hash              bytea NOT NULL,                         -- HMAC para búsqueda sin PII en claro
    email_ciphertext        bytea NOT NULL,                         -- PII cifrada (clave individual)
    email_key_id            text NOT NULL,
    invited_by_user_id      uuid,                                   -- lógica → cmp_identity.users
    status                  text NOT NULL
                            CHECK (status IN ('Pending','Accepted','Cancelled','Expired')),
    token_hash              bytea NOT NULL,
    expires_at              timestamptz NOT NULL,
    accepted_at             timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now()
    -- [RLS]
);

CREATE INDEX ix_invitations_company_status ON cmp_identity.invitations (company_id, status);
-- Índice único parcial: una sola invitación pendiente por correo y empresa (Sección 4.1).
CREATE UNIQUE INDEX ux_invitations_pending
    ON cmp_identity.invitations (company_id, email_hash)
    WHERE status = 'Pending';
```

> Nota: solo `users`, `user_mfa_factors`, `user_sessions` y `refresh_tokens` son tablas **globales** (sin `company_id`): el Principal de Identidad Global y sus credenciales/sesiones trascienden a una empresa. `invitations` y `company_memberships` son tablas **multi-tenant** (`company_id uuid NOT NULL`) y llevan política RLS estricta por `company_id`.

### 3.3. Esquema `cmp_products` y `cmp_modules`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_products;
CREATE SCHEMA IF NOT EXISTS cmp_modules;

-- Catálogo global (no multi-tenant).
CREATE TABLE cmp_products.products (
    id                      uuid PRIMARY KEY,                       -- ProductId UUID v7
    name                    text NOT NULL,
    status                  text NOT NULL CHECK (status IN ('Active','Retired')),
    declared_capabilities   jsonb NOT NULL DEFAULT '[]'::jsonb,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE cmp_modules.modules (
    id                      uuid PRIMARY KEY,                       -- ModuleId UUID v7
    product_id              uuid NOT NULL REFERENCES cmp_products.products(id),
    name                    text NOT NULL,
    commercial_status       text NOT NULL CHECK (commercial_status IN ('Active','Retired')),
    declared_capabilities   jsonb NOT NULL DEFAULT '[]'::jsonb,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_modules_product ON cmp_modules.modules (product_id);
```

### 3.4. Esquema `cmp_subscriptions`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_subscriptions;

-- Suscripción mensual con período de cobertura explícito (Secciones 8.1 y 8.3).
CREATE TABLE cmp_subscriptions.subscriptions (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    module_id               uuid NOT NULL,                          -- lógica → cmp_modules
    status                  text NOT NULL
                            CHECK (status IN ('PendingPayment','Active','Expired','Cancelled')),
    coverage_start_at       timestamptz NOT NULL,                   -- Sección 8.1
    coverage_end_at         timestamptz NOT NULL,                   -- Sección 8.1
    grace_period_ends_at    timestamptz,                            -- Sección 8.3 (configurable)
    anniversary_day         smallint NOT NULL,                      -- día del ciclo mensual
    cancelled_at            timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (coverage_end_at > coverage_start_at)
);

-- Índice líder multi-tenant.
CREATE INDEX ix_subscriptions_company ON cmp_subscriptions.subscriptions (company_id, module_id, status);
-- UNIQUE parcial: una sola suscripción activa por empresa y módulo (Sección 4.1).
CREATE UNIQUE INDEX ux_subscriptions_active_per_module
    ON cmp_subscriptions.subscriptions (company_id, module_id)
    WHERE status IN ('PendingPayment','Active');
```

### 3.5. Esquema `cmp_billing`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_billing;

-- Factura externa (Sección 9.1): sin importes, monedas ni métodos de pago (Sección 2.2).
CREATE TABLE cmp_billing.invoices (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    external_document_ref   text NOT NULL,                          -- documento externo
    issued_at               timestamptz NOT NULL,
    due_at                  timestamptz NOT NULL,
    paid_at                 timestamptz,                            -- fecha efectiva de pago (9.3)
    status                  text NOT NULL CHECK (status IN ('Pending','Paid','Anulada')),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (paid_at IS NULL OR status = 'Paid')
);

CREATE INDEX ix_invoices_company_status_due ON cmp_billing.invoices (company_id, status, due_at);

-- Ítems por concepto/módulo con período de cobertura (Sección 9.1).
CREATE TABLE cmp_billing.invoice_items (
    id                      uuid PRIMARY KEY,
    invoice_id              uuid NOT NULL REFERENCES cmp_billing.invoices(id) ON DELETE CASCADE,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies (RLS propia: no se hereda por FK)
    subscription_id         uuid NOT NULL,                          -- lógica → cmp_subscriptions
    module_id               uuid NOT NULL,                          -- lógica → cmp_modules
    coverage_start_at       timestamptz NOT NULL,                   -- Sección 9.1
    coverage_end_at         timestamptz NOT NULL,                   -- Sección 9.1
    created_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (coverage_end_at > coverage_start_at)
);

CREATE INDEX ix_invoice_items_subscription
    ON cmp_billing.invoice_items (subscription_id, coverage_start_at, coverage_end_at);

-- Trazabilidad de anulaciones (Sección 9.4): original ↔ reemplazo.
CREATE TABLE cmp_billing.invoice_replacements (
    id                      uuid PRIMARY KEY,
    original_invoice_id     uuid NOT NULL REFERENCES cmp_billing.invoices(id),
    replacement_invoice_id  uuid NOT NULL REFERENCES cmp_billing.invoices(id),
    reason                  text NOT NULL,
    performed_by            uuid NOT NULL,                          -- lógica → cmp_identity.users
    performed_at            timestamptz NOT NULL DEFAULT now(),
    CHECK (original_invoice_id <> replacement_invoice_id)
);

CREATE UNIQUE INDEX ux_invoice_replacements_original
    ON cmp_billing.invoice_replacements (original_invoice_id);
```

### 3.6. Esquema `cmp_licenses`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_licenses;

CREATE TABLE cmp_licenses.licenses (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    subscription_id         uuid NOT NULL,                          -- lógica → cmp_subscriptions
    module_id               uuid NOT NULL,                          -- lógica → cmp_modules
    status                  text NOT NULL
                            CHECK (status IN ('PendingPayment','Active','Suspended','Expired')),
    coverage_start_at       timestamptz NOT NULL,
    coverage_end_at         timestamptz NOT NULL,
    activated_at            timestamptz,
    suspended_at            timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (coverage_end_at > coverage_start_at)
);

CREATE INDEX ix_licenses_company_status ON cmp_licenses.licenses (company_id, status);
CREATE INDEX ix_licenses_subscription ON cmp_licenses.licenses (subscription_id);

-- Signed License Leases de 72 h (Sección 11.7).
CREATE TABLE cmp_licenses.signed_license_leases (
    id                      uuid PRIMARY KEY,
    license_id              uuid NOT NULL,                          -- lógica → cmp_licenses.licenses
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies (RLS propia: no se hereda por FK)
    lease_token             text NOT NULL,                          -- lease firmado (JWS)
    issued_at               timestamptz NOT NULL,
    expires_at              timestamptz NOT NULL,                   -- issued_at + 72 h
    consumed_at             timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now()
    -- [RLS]
);

CREATE INDEX ix_leases_license_expires ON cmp_licenses.signed_license_leases (license_id, expires_at);

-- Solicitudes de módulos adicionales (Sección 8.5).
CREATE TABLE cmp_licenses.module_requests (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    module_id               uuid NOT NULL,                          -- lógica → cmp_modules
    requested_by_user_id    uuid NOT NULL,                          -- lógica → cmp_identity.users
    status                  text NOT NULL
                            CHECK (status IN ('Pending','Approved','Rejected','Cancelled')),
    rejection_reason        text,
    decided_by_user_id      uuid,                                   -- lógica → cmp_identity.users
    decided_at              timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (status <> 'Rejected' OR (rejection_reason IS NOT NULL
                                    AND decided_by_user_id IS NOT NULL
                                    AND decided_at IS NOT NULL))
);

CREATE INDEX ix_module_requests_company_status ON cmp_licenses.module_requests (company_id, status);
```

### 3.7. Esquema `cmp_events`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_events;

-- Transactional Outbox (Sección 11.5): se inserta en la misma transacción del negocio.
CREATE TABLE cmp_events.outbox_messages (
    id                      uuid PRIMARY KEY,
    company_id              uuid,                                   -- lógica → cmp_companies (nullable: eventos globales)
    event_type              text NOT NULL,                          -- p. ej. LicenseActivated
    schema_version          text NOT NULL,                          -- Sección 11.4
    occurred_at             timestamptz NOT NULL,
    correlation_id          uuid,
    payload                 jsonb NOT NULL,
    status                  text NOT NULL DEFAULT 'Pending'
                            CHECK (status IN ('Pending','Processing','Delivered','Failed')),
    attempts                integer NOT NULL DEFAULT 0,
    next_attempt_at         timestamptz NOT NULL DEFAULT now(),
    last_error              text,
    processed_at            timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now()
);

-- Índice de consumo del Worker: pendientes ordenados por próxima entrega.
CREATE INDEX ix_outbox_pending ON cmp_events.outbox_messages (status, next_attempt_at)
    WHERE status IN ('Pending','Failed');

-- Dead Letter (Sección 11.5): fallos permanentes para reprocesamiento manual.
CREATE TABLE cmp_events.dead_letter_messages (
    id                      uuid PRIMARY KEY,
    outbox_message_id       uuid NOT NULL REFERENCES cmp_events.outbox_messages(id),
    event_type              text NOT NULL,
    payload                 jsonb NOT NULL,
    failure_reason          text NOT NULL,
    failed_at               timestamptz NOT NULL DEFAULT now(),
    reprocessed_at          timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_dead_letter_pending ON cmp_events.dead_letter_messages (failed_at)
    WHERE reprocessed_at IS NULL;

-- Endpoints de webhooks por producto (Secciones 11.4 y 11.6).
CREATE TABLE cmp_events.webhook_endpoints (
    id                      uuid PRIMARY KEY,
    product_id              uuid NOT NULL,                          -- lógica → cmp_products
    url                     text NOT NULL,
    hmac_secret_key_id      text NOT NULL,                          -- clave en Secret Manager, nunca en claro
    is_active               boolean NOT NULL DEFAULT true,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_webhook_endpoints_product ON cmp_events.webhook_endpoints (product_id) WHERE is_active;

-- Entregas con reintentos, ACK e idempotencia (Sección 11.5).
CREATE TABLE cmp_events.webhook_deliveries (
    id                      uuid PRIMARY KEY,
    outbox_message_id       uuid NOT NULL REFERENCES cmp_events.outbox_messages(id),
    webhook_endpoint_id     uuid NOT NULL REFERENCES cmp_events.webhook_endpoints(id),
    attempt                 integer NOT NULL DEFAULT 1,
    status                  text NOT NULL
                            CHECK (status IN ('Pending','Success','Failed','DeadLetter')),
    response_status_code    integer,
    delivered_at            timestamptz,
    next_attempt_at         timestamptz,
    last_error              text,
    created_at              timestamptz NOT NULL DEFAULT now(),
    UNIQUE (outbox_message_id, webhook_endpoint_id, attempt)
);

CREATE INDEX ix_webhook_deliveries_pending
    ON cmp_events.webhook_deliveries (status, next_attempt_at);
```

### 3.8. Esquema `cmp_audit`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_audit;

-- Auditoría append-only con encadenamiento criptográfico (Sección 14).
-- Sin PII directa: las personas se referencian por UserId (UUID v7).
CREATE TABLE cmp_audit.audit_entries (
    id                      uuid PRIMARY KEY,
    sequence_number         bigint NOT NULL,                        -- orden estricto de la cadena
    occurred_at             timestamptz NOT NULL,
    actor_type              text NOT NULL CHECK (actor_type IN ('User','Process','System')),
    actor_id                uuid,                                   -- UserId o identificador de proceso (sin PII)
    company_id              uuid,                                   -- lógica → cmp_companies (opcional)
    operation               text NOT NULL,
    entity                  text NOT NULL,
    entity_id               uuid,
    before_state            jsonb,                                  -- sin PII: solo IDs técnicos
    after_state             jsonb,                                  -- sin PII: solo IDs técnicos
    origin                  text NOT NULL,
    correlation_id          uuid,
    previous_hash           bytea NOT NULL,                         -- hash del registro anterior
    entry_hash              bytea NOT NULL,                         -- SHA-256(previous_hash + payload)
    created_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX ux_audit_sequence ON cmp_audit.audit_entries (sequence_number);
CREATE INDEX ix_audit_entries_company_time ON cmp_audit.audit_entries (company_id, created_at);
CREATE INDEX ix_audit_entries_entity ON cmp_audit.audit_entries (entity, entity_id);
```

Protección append-only (bloquea `UPDATE`/`DELETE` incluso para el rol de aplicación con bypass):

```sql
-- El rol de aplicación solo tiene INSERT sobre la tabla (sin SELECT/UPDATE/DELETE).
REVOKE UPDATE, DELETE, TRUNCATE ON cmp_audit.audit_entries FROM cmp_app, cmp_worker, cmp_admin_bypass;

-- Trigger de defensa en profundidad: bloquea UPDATE/DELETE incluso si se conceden permisos por error.
CREATE OR REPLACE FUNCTION cmp_audit.block_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit_entries es append-only: % prohibido', TG_OP;
END;
$$;

CREATE TRIGGER trg_audit_no_update
    BEFORE UPDATE OR DELETE ON cmp_audit.audit_entries
    FOR EACH ROW EXECUTE FUNCTION cmp_audit.block_mutation();
```

> El encadenamiento (`previous_hash` → `entry_hash`) se valida con `scripts/verify-audit-chain.ps1` (Doc 01, Sección 3.1). La PII reside cifrada en `cmp_identity` con claves desacopladas (Crypto-Shredding, Sección 14 de la constitución); la auditoría solo referencia `actor_id`.

### 3.9. Esquema `cmp_documents`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_documents;

-- Solo metadatos: el contenido vive en Object Storage S3/MinIO (Sección 13.1).
-- Prohibido BYTEA (Sección 13.1 de la constitución y Doc 01, Sección 3.1).
CREATE TABLE cmp_documents.document_metadata (
    id                      uuid PRIMARY KEY,
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    storage_key             text NOT NULL,                          -- clave del objeto en S3/MinIO
    sha256_hash             bytea NOT NULL,                         -- integridad (Sección 13.6)
    mime_type               text NOT NULL,
    size_bytes              bigint NOT NULL CHECK (size_bytes > 0 AND size_bytes <= 10485760), -- 10 MB
    file_extension          text NOT NULL,
    document_type           text NOT NULL,                          -- p. ej. InvoiceOriginal
    status                  text NOT NULL CHECK (status IN ('Active','Archived','Deleted')),
    uploaded_by_user_id     uuid,                                   -- lógica → cmp_identity.users
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (size_bytes > 0)
);

CREATE UNIQUE INDEX ux_documents_storage_key ON cmp_documents.document_metadata (storage_key);
CREATE INDEX ix_documents_company_type_status
    ON cmp_documents.document_metadata (company_id, document_type, status);
```

### 3.9bis. Esquema `cmp_authorization`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_authorization;

-- Roles estándar de plataforma y personalizados por empresa (Sección 7.4).
CREATE TABLE cmp_authorization.roles (
    id                      uuid PRIMARY KEY,
    company_id              uuid,                                   -- NULL = rol estándar de plataforma; NOT NULL = rol personalizado de empresa
    name                    text NOT NULL,
    is_standard             boolean NOT NULL DEFAULT false,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS] (política: company_id IS NULL OR company_id = contexto)
    CHECK (is_standard = (company_id IS NULL))
);

CREATE UNIQUE INDEX ux_roles_company_name ON cmp_authorization.roles (COALESCE(company_id, '00000000-0000-0000-0000-000000000000'::uuid), name);

CREATE TABLE cmp_authorization.role_permissions (
    id                      uuid PRIMARY KEY,
    role_id                 uuid NOT NULL REFERENCES cmp_authorization.roles(id) ON DELETE CASCADE,
    permission_key          text NOT NULL,                          -- p. ej. "licenses.activate"
    created_at              timestamptz NOT NULL DEFAULT now(),
    UNIQUE (role_id, permission_key)
);

CREATE INDEX ix_role_permissions_role ON cmp_authorization.role_permissions (role_id);

-- Roles de producto asignados a una membresía (Sección 7.4).
CREATE TABLE cmp_authorization.membership_product_roles (
    id                      uuid PRIMARY KEY,
    membership_id           uuid NOT NULL,                          -- lógica → cmp_identity.company_memberships
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    product_id              uuid NOT NULL,                          -- lógica → cmp_products
    role_id                 uuid NOT NULL REFERENCES cmp_authorization.roles(id),
    created_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    UNIQUE (membership_id, product_id)
);

-- Permisos individuales permanentes/temporales (Sección 7.5): soportan Deny-overrides.
CREATE TABLE cmp_authorization.membership_permission_overrides (
    id                      uuid PRIMARY KEY,
    membership_id           uuid NOT NULL,                          -- lógica → cmp_identity.company_memberships
    company_id              uuid NOT NULL,                          -- lógica → cmp_companies
    permission_key          text NOT NULL,
    effect                  text NOT NULL CHECK (effect IN ('Allow','Deny')),  -- Deny-overrides (Sección 7.5)
    expires_at              timestamptz,                            -- NULL = permanente; temporal = con vencimiento
    granted_by_user_id      uuid NOT NULL,                          -- lógica → cmp_identity.users
    created_at              timestamptz NOT NULL DEFAULT now(),
    -- [RLS]
    CHECK (expires_at IS NULL OR expires_at > created_at)
);

CREATE INDEX ix_membership_overrides_membership
    ON cmp_authorization.membership_permission_overrides (membership_id, permission_key);
```

> Nota: `membership_product_roles` y `membership_permission_overrides` referencian lógicamente a `cmp_identity.company_memberships` (sin FK física, por ser esquemas de módulos distintos). Las restricciones de unicidad exactas se definen en el documento del módulo Authorization (Doc 05).

### 3.9ter. Esquema `cmp_integrations`

```sql
CREATE SCHEMA IF NOT EXISTS cmp_integrations;

-- Credenciales M2M de productos satélite (Secciones 11.2 y 11.3).
CREATE TABLE cmp_integrations.m2m_credentials (
    id                      uuid PRIMARY KEY,
    product_id              uuid NOT NULL,                          -- lógica → cmp_products
    client_id               text NOT NULL,
    secret_hash             bytea NOT NULL,                         -- hash seguro, nunca el secreto en claro
    approved_capabilities   jsonb NOT NULL DEFAULT '[]'::jsonb,     -- techo de capacidades aprobadas
    status                  text NOT NULL
                            CHECK (status IN ('Active','Revoked','Expired')),
    expires_at              timestamptz,
    revoked_at              timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX ux_m2m_credentials_client_id ON cmp_integrations.m2m_credentials (client_id);

-- Aprobaciones de capacidades por producto (techo de capacidades, Sección 7.5).
CREATE TABLE cmp_integrations.product_capability_approvals (
    id                      uuid PRIMARY KEY,
    product_id              uuid NOT NULL,                          -- lógica → cmp_products
    capability_key          text NOT NULL,
    approved_by_user_id     uuid NOT NULL,                          -- lógica → cmp_identity.users
    approved_at             timestamptz NOT NULL DEFAULT now(),
    revoked_at              timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    UNIQUE (product_id, capability_key)
);

CREATE INDEX ix_capability_approvals_product ON cmp_integrations.product_capability_approvals (product_id);
```

> Nota: las restricciones de unicidad exactas de `cmp_integrations` se detallan en el documento del módulo Integrations (Doc 10).

### 3.10. Bloque RLS estándar (`-- [RLS]`)

Aplicado a toda tabla marcada con `-- [RLS]` en las secciones anteriores (patrón del Doc 01, Sección 5.6):

```sql
-- Plantilla aplicada a cada tabla multi-tenant (ejemplo: cmp_licenses.licenses)
ALTER TABLE cmp_licenses.licenses ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_licenses.licenses FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON cmp_licenses.licenses
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on')
    WITH CHECK (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                OR current_setting('app.bypass_rls', true) = 'on');
```

Tablas multi-tenant que reciben este bloque: `cmp_identity.company_memberships`, `cmp_identity.invitations`, `cmp_subscriptions.subscriptions`, `cmp_billing.invoices`, `cmp_billing.invoice_items`, `cmp_licenses.licenses`, `cmp_licenses.signed_license_leases`, `cmp_licenses.module_requests`, `cmp_documents.document_metadata`, y las tablas multi-tenant de los esquemas restantes (`cmp_notifications`, `cmp_privacy`, `cmp_security_incidents`, `cmp_administration`) definidas en los documentos 03–17.

Tablas **globales** (sin RLS por `CompanyId`): `cmp_companies.companies`, `cmp_identity.users`, `cmp_identity.user_mfa_factors`, `cmp_identity.user_sessions`, `cmp_identity.refresh_tokens`, `cmp_products.products`, `cmp_modules.modules`, `cmp_events.outbox_messages` (acceso global del Worker), `cmp_events.webhook_endpoints`, `cmp_audit.audit_entries` (acceso controlado por roles).

> Regla general: en PostgreSQL el RLS **no se hereda por FK**. Toda tabla hija multi-tenant debe declarar su propia columna `company_id uuid NOT NULL` y su propia política RLS, aunque su padre ya la tenga.

---

## 4. Reglas de integridad, índices críticos y estrategia de migraciones

### 4.1. Restricciones UNIQUE parciales críticas

| Restricción | DDL | Regla de negocio |
|---|---|---|
| Una sola suscripción activa por empresa y módulo | `ux_subscriptions_active_per_module` (Sección 3.4) | Sección 8.4: una nueva contratación crea una nueva suscripción; no pueden coexistir dos activas del mismo módulo. |
| Una sola invitación pendiente por correo y empresa | `CREATE UNIQUE INDEX ux_invitations_pending ON cmp_identity.invitations (company_id, email_hash) WHERE status = 'Pending';` | Sección 7.1: invitaciones de un solo uso; evita duplicados mientras la primera esté vigente. |
| Una sola factura activa cubriendo el mismo período de un concepto | Índice único parcial válido sobre columnas directas: `CREATE UNIQUE INDEX ux_invoice_items_active_period ON cmp_billing.invoice_items (subscription_id, coverage_start_at, coverage_end_at);` (PostgreSQL prohíbe subconsultas en predicados de índices únicos, por lo que la exclusión de facturas anuladas **no** se expresa en el índice). El solapamiento de rangos se valida en el dominio con `tstzrange` y exclusión (`EXCLUDE USING gist (subscription_id WITH =, tstzrange(coverage_start_at, coverage_end_at) WITH &&) WHERE status <> 'Anulada'` a nivel de aplicación) y se verifica en pruebas de integración. | Sección 9.2: evita dos facturas activas cubriendo el mismo período de un módulo. |
| Un solo reemplazo por factura anulada | `ux_invoice_replacements_original` (Sección 3.5) | Sección 9.4: cada anulación genera exactamente un reemplazo. |
| Unicidad de email global | `ux_users_email_hash` (Sección 3.2) | Sección 6.2: el correo identifica al Principal de Identidad Global. |
| Membresía única por usuario y empresa | `UNIQUE (user_id, company_id)` en `company_memberships` | Sección 6.2. |
| Secuencia estricta de auditoría | `ux_audit_sequence` (Sección 3.8) | Sección 14: la cadena de hashes no admite huecos ni reordenamientos. |
| Entrega idempotente de webhooks | `UNIQUE (outbox_message_id, webhook_endpoint_id, attempt)` (Sección 3.7) | Sección 11.5: idempotencia de distribución. |

### 4.2. Índices críticos por patrón de consulta

| Consulta dominante | Índice |
|---|---|
| Facturas vencidas e impagas por empresa (mora, Sección 10.2) | `ix_invoices_company_status_due (company_id, status, due_at)` |
| Suscripciones activas por empresa y módulo | `ix_subscriptions_company` + `ux_subscriptions_active_per_module` |
| Cobertura de licencias por suscripción (validación de anulación, 9.4) | `ix_invoice_items_subscription`, `ix_licenses_subscription` |
| Consumo del Outbox por el Worker | `ix_outbox_pending` (parcial, `WHERE status IN ('Pending','Failed')`) |
| Entregas de webhooks pendientes | `ix_webhook_deliveries_pending` |
| Auditoría por empresa y rango temporal | `ix_audit_entries_company_time` |
| Sesiones activas de un usuario | `ix_user_sessions_user_active` (parcial) |
| Conteo de usuarios activos + invitaciones vigentes (límite 7.2/7.3) | `ix_company_memberships_company` + `ix_invitations_company_status` |

### 4.3. Estrategia de migraciones expand-and-contract

Toda migración se divide en dos fases desplegables de forma independiente, garantizando compatibilidad hacia atrás (Sección 20.2 de la constitución: despliegues compatibles con versiones anteriores, sin downtime):

**Fase Expand (compatible hacia atrás):**

1. Crear tablas, columnas nuevas (nullable o con default), índices `CONCURRENTLY` y políticas RLS **sin** eliminar nada.
2. Desplegar el código que escribe en la estructura nueva y en la antigua (dual-write) o que lee de la nueva con fallback.
3. Backfill de datos en lotes idempotentes, fuera del camino crítico.

**Fase Contract (solo cuando nada depende de lo antiguo):**

4. Verificar en Staging (Sección 20.1) que ninguna versión desplegada lee la estructura antigua.
5. Eliminar columnas, índices y constraints antiguos en una migración posterior, con aprobación obligatoria para Producción (Sección 20.2).

Reglas operativas:

- Toda migración es **compatible hacia atrás** con la versión de API/Worker desplegada en ese momento: nunca se renombra ni se elimina en el mismo cambio que introduce lo nuevo.
- Los índices se crean con `CREATE INDEX CONCURRENTLY` (sin bloquear escrituras); las migraciones se ejecutan con el rol `cmp_migrator` (Doc 01, Sección 5.2) desde el pipeline, nunca manualmente.
- Las migraciones se validan obligatoriamente en Staging antes de promover a Producción (Sección 20.1).
- Cada migración es idempotente en su aplicación (`IF NOT EXISTS` / `IF EXISTS`) y se registra en auditoría como operación de sistema.
- Los cambios incompatibles con datos existentes requieren ADR y aprobación explícita del propietario (Sección 21.4).

---

## 5. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 2.2 / 9.3 Sin importes, monedas ni métodos de pago | Sección 3.5 (`invoices`) |
| 4.2 BD compartida + CompanyId + RLS obligatorio | Secciones 1.1 (R2), 3.10 |
| 6.2 Identidad global + CompanyMembership | Sección 3.2 (`users`, `company_memberships`) |
| 6.3 Sesión base global, refresh tokens | Sección 3.2 (`user_sessions`, `refresh_tokens`) |
| 7.1 Invitaciones con identidad global | Sección 3.2 (`invitations`) |
| 8.1 / 8.3 Cobertura y período de gracia | Sección 3.4 (`coverage_*`, `grace_period_ends_at`) |
| 8.5 Solicitudes de módulos | Sección 3.6 (`module_requests`) |
| 9.1 Cobertura por concepto en facturas | Sección 3.5 (`invoice_items.coverage_*`) |
| 9.4 Trazabilidad de anulaciones | Sección 3.5 (`invoice_replacements`) |
| 11.5 Outbox, Dead Letter, idempotencia | Sección 3.7 |
| 11.6 Webhooks HMAC (secretos en Secret Manager) | Sección 3.7 (`webhook_endpoints`) |
| 11.7 Signed License Leases 72 h | Sección 3.6 (`signed_license_leases`) |
| 13.1 Sin BYTEA; metadatos + SHA-256 | Sección 3.9 |
| 14 Append-only + hash chaining + sin PII | Sección 3.8 |
| 14 / 16.2 Crypto-Shredding (PII cifrada desacoplada) | Sección 3.2 (`users`, `invitations`) |
| 23.5 `timestamptz` UTC estricto | Convenciones (Sección 3) |
| 24.1 UUID v7 por aplicación | Sección 1.1 (D1) |
| 20.2 Migraciones compatibles hacia atrás | Sección 4.3 |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 3 de la Sección 26 (Companies y aislamiento).

---

**Fin de la Especificación de Arquitectura N.º 02 — CMP v0.2.1**


