-- ============================================================
-- Migración 0001 — cmp_subscriptions (Doc 02 §3.4, Doc 07 §2.1)
-- Multi-tenant: RLS estricto por company_id (constitution §4.2).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_subscriptions;

-- Suscripción: contrato comercial empresa-producto (constitution §8.1).
-- Sin datos monetarios (constitution §2.2).
CREATE TABLE IF NOT EXISTS cmp_subscriptions.subscriptions (
    id                          uuid        PRIMARY KEY,    -- SubscriptionId UUID v7 (app)
    company_id                  uuid        NOT NULL,       -- lógica → cmp_companies (Doc 02 R8)
    product_id                  uuid        NOT NULL,       -- lógica → cmp_products (Doc 02 R8)
    billing_cycle               text        NOT NULL
                                CHECK (billing_cycle IN ('Monthly','Annual')),
    start_date                  timestamptz NOT NULL,
    current_period_end          timestamptz NOT NULL,
    user_quota_limit            integer     NOT NULL
                                CHECK (user_quota_limit > 0),           -- constitution §7.2
    contracted_module_ids       jsonb       NOT NULL DEFAULT '[]'::jsonb,
    contracted_capability_keys  jsonb       NOT NULL DEFAULT '[]'::jsonb,
    status                      text        NOT NULL
                                CHECK (status IN ('Active','GracePeriod','Suspended','Cancelled','Expired')),
    grace_period_ends_at        timestamptz,
    cancelled_at                timestamptz,
    renewal_requested_for_period_end timestamptz,
    created_at                  timestamptz NOT NULL DEFAULT now(),
    CHECK (current_period_end > start_date)
);

-- Índice líder multi-tenant (Doc 02 §3.4).
CREATE INDEX IF NOT EXISTS ix_subscriptions_company
    ON cmp_subscriptions.subscriptions (company_id, product_id, status);

-- UNIQUE parcial: una sola suscripción activa por empresa y producto (Doc 02 §3.4).
CREATE UNIQUE INDEX IF NOT EXISTS ux_subscriptions_active_per_company_product
    ON cmp_subscriptions.subscriptions (company_id, product_id)
    WHERE status IN ('Active','GracePeriod');

-- ============================================================
-- RLS estricta por company_id (constitution §4.2, Doc 03 §3.2).
-- ============================================================
ALTER TABLE cmp_subscriptions.subscriptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_subscriptions.subscriptions FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation_subscriptions ON cmp_subscriptions.subscriptions;
CREATE POLICY tenant_isolation_subscriptions
    ON cmp_subscriptions.subscriptions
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
        GRANT USAGE ON SCHEMA cmp_subscriptions TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO cmp_app;
    END IF;
END $$;
