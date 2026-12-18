-- ============================================================
-- Migración 0001 — Módulo Integrations (W3-T6, Doc 09 §2–4)
-- Credenciales M2M y techo de capacidades por producto.
--
-- AMPLIACIÓN frente al DDL canónico de Doc 02 §3.9ter (descrita
-- en Doc 09 §2.1): rotated_secret_hash, grace_rotation_ends_at y
-- el estado 'Rotated'. La revisión del Doc 02 se hace aparte.
--
-- Tablas GLOBALES (sin company_id, Doc 02 §3.9ter): el acceso se
-- controla por rol (CMP Admin Full) y auditoría, no por RLS.
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_integrations;

CREATE TABLE IF NOT EXISTS cmp_integrations.m2m_credentials (
    id                      uuid PRIMARY KEY,       -- CredentialId UUID v7 (app)
    product_id              uuid NOT NULL,          -- lógica → cmp_products (Doc 02 R8)
    client_id               text NOT NULL,
    secret_hash             bytea NOT NULL,         -- HMAC-SHA256(pepper, secret); nunca el secreto en claro
    rotated_secret_hash     bytea,                  -- hash del secreto anterior durante la ventana de gracia
    approved_capabilities   jsonb NOT NULL DEFAULT '[]'::jsonb,
    status                  text NOT NULL
                            CHECK (status IN ('Active','Rotated','Revoked','Expired')),
    expires_at              timestamptz,
    grace_rotation_ends_at  timestamptz,
    revoked_at              timestamptz,
    revoked_reason          text,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_m2m_credentials_client_id
    ON cmp_integrations.m2m_credentials (client_id);

CREATE INDEX IF NOT EXISTS ix_m2m_credentials_product
    ON cmp_integrations.m2m_credentials (product_id);

CREATE TABLE IF NOT EXISTS cmp_integrations.product_capability_approvals (
    id                      uuid PRIMARY KEY,       -- ProductCapabilityApprovalId UUID v7 (app)
    product_id              uuid NOT NULL,          -- lógica → cmp_products (Doc 02 R8)
    capability_key          text NOT NULL,
    approved_by_user_id     uuid NOT NULL,          -- lógica → cmp_identity.users
    approved_at             timestamptz NOT NULL DEFAULT now(),
    revoked_at              timestamptz,
    created_at              timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ux_product_capability_approvals_product_key
        UNIQUE (product_id, capability_key)
);

CREATE INDEX IF NOT EXISTS ix_capability_approvals_product
    ON cmp_integrations.product_capability_approvals (product_id);

-- Permisos: la API gestiona y valida credenciales; el Worker ejecuta el
-- CredentialRotationSweeper (purga del secreto anterior y expiración).
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT USAGE ON SCHEMA cmp_integrations TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_integrations TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT USAGE ON SCHEMA cmp_integrations TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_integrations TO cmp_worker;
    END IF;
END $$;
