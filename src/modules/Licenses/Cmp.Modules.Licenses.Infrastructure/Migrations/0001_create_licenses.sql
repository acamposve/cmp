-- ============================================================
-- Migración 0001 — cmp_licenses (Doc 02 §3.6, Doc 07 §2.2)
-- Multi-tenant: RLS estricta por company_id (constitution §4.2).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_licenses;

-- Licencia: derecho de uso derivado de una suscripción pagada (constitution §8.2).
-- Sin trials gratuitos (constitution §8.2); sin datos monetarios (§2.2).
CREATE TABLE IF NOT EXISTS cmp_licenses.licenses (
    id                  uuid        PRIMARY KEY,    -- LicenseId UUID v7 (app)
    company_id          uuid        NOT NULL,       -- lógica → cmp_companies (Doc 02 R8)
    subscription_id     uuid        NOT NULL,       -- lógica → cmp_subscriptions (Doc 02 R8)
    product_id          uuid        NOT NULL,       -- lógica → cmp_products (Doc 02 R8)
    status              text        NOT NULL
                        CHECK (status IN ('Active','Suspended','Revoked','Expired')),
    issued_at           timestamptz NOT NULL,
    suspended_at        timestamptz,
    revoked_at          timestamptz,
    suspension_reason   text,
    CHECK (revoked_at IS NULL OR status = 'Revoked'),
    CHECK (suspended_at IS NULL OR status IN ('Suspended','Revoked','Expired'))
);

CREATE INDEX IF NOT EXISTS ix_licenses_company_status
    ON cmp_licenses.licenses (company_id, status);

CREATE INDEX IF NOT EXISTS ix_licenses_subscription
    ON cmp_licenses.licenses (subscription_id);

-- UNIQUE parcial: una sola licencia activa por empresa y producto.
CREATE UNIQUE INDEX IF NOT EXISTS ux_licenses_active_per_company_product
    ON cmp_licenses.licenses (company_id, product_id)
    WHERE status = 'Active';

-- ============================================================
-- RLS estricta por company_id (constitution §4.2, Doc 03 §3.2).
-- ============================================================
ALTER TABLE cmp_licenses.licenses ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_licenses.licenses FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation_licenses ON cmp_licenses.licenses;
CREATE POLICY tenant_isolation_licenses
    ON cmp_licenses.licenses
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- Permisos: el rol de aplicación opera vía RLS; el owner (migraciones) administra.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT USAGE ON SCHEMA cmp_licenses TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_licenses TO cmp_app;
    END IF;
END $$;
