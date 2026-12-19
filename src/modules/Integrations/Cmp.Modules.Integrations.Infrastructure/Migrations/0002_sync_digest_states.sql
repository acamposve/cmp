-- ============================================================
-- Migración 0002 — Sync Digest de estado (W3-T7, Doc 09 §5)
-- Estado técnico por (company_id, product_id) con epochs monótonos.
-- Tabla de Integrations aislada por company_id (RLS), sin PII.
-- ============================================================

CREATE TABLE IF NOT EXISTS cmp_integrations.sync_digest_states (
    id                      uuid        PRIMARY KEY,
    company_id              uuid        NOT NULL,       -- lógica → cmp_companies
    product_id              uuid        NOT NULL,       -- lógica → cmp_products
    state_epoch             bigint      NOT NULL CHECK (state_epoch >= 1),
    permissions_epoch       bigint      NOT NULL CHECK (permissions_epoch >= 1),
    state_fingerprint       text        NOT NULL,
    permissions_fingerprint text        NOT NULL,
    last_digest             text        NOT NULL,
    computed_at             timestamptz NOT NULL,
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_sync_digest_states_company_product
    ON cmp_integrations.sync_digest_states (company_id, product_id);

CREATE INDEX IF NOT EXISTS ix_sync_digest_states_company
    ON cmp_integrations.sync_digest_states (company_id);

-- El registro es por empresa y producto; RLS defensivo (la API M2M consulta con
-- contexto de plataforma acotado al producto autorizado, Doc 09 §5.2).
ALTER TABLE cmp_integrations.sync_digest_states ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_integrations.sync_digest_states FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation_sync_digest_states ON cmp_integrations.sync_digest_states;
CREATE POLICY tenant_isolation_sync_digest_states
    ON cmp_integrations.sync_digest_states
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on')
    WITH CHECK (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on');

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
