-- ============================================================
-- Migración 0001 — cmp_billing (Doc 02 §3.5, Doc 08 §2)
-- Multi-tenant: RLS estricto por company_id (constitution §4.2).
-- Cero datos monetarios (constitution §2.2, ADR-0007).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_billing;

-- Factura externa (constitution §9.1): sin importes, monedas ni métodos de pago.
CREATE TABLE IF NOT EXISTS cmp_billing.invoices (
    id                      uuid        PRIMARY KEY,    -- InvoiceId UUID v7 (app)
    company_id              uuid        NOT NULL,       -- lógica → cmp_companies (Doc 02 R8)
    external_document_ref   text        NOT NULL,       -- documento externo (constitution §9.1)
    issued_at               timestamptz NOT NULL,
    due_at                  timestamptz NOT NULL,
    paid_at                 timestamptz,                -- fecha efectiva de pago (constitution §9.3)
    status                  text        NOT NULL
                            CHECK (status IN ('Pending','Paid','Anulada')),
    created_at              timestamptz NOT NULL DEFAULT now(),
    CHECK (paid_at IS NULL OR status = 'Paid'),
    CHECK (due_at > issued_at)
);

-- Índice líder multi-tenant (Doc 02 §3.5).
CREATE INDEX IF NOT EXISTS ix_invoices_company_status_due
    ON cmp_billing.invoices (company_id, status, due_at);

-- I-7: unicidad por empresa de referencias externas vigentes (no anuladas).
CREATE UNIQUE INDEX IF NOT EXISTS ux_invoices_company_external_ref_active
    ON cmp_billing.invoices (company_id, external_document_ref)
    WHERE status <> 'Anulada';

-- Ítems por concepto/módulo con período de cobertura (constitution §9.1).
-- RLS propia: no se hereda por FK (Doc 02 §3.5).
CREATE TABLE IF NOT EXISTS cmp_billing.invoice_items (
    id                      uuid        PRIMARY KEY,    -- InvoiceItemId UUID v7 (app)
    invoice_id              uuid        NOT NULL REFERENCES cmp_billing.invoices(id) ON DELETE CASCADE,
    company_id              uuid        NOT NULL,       -- lógica → cmp_companies (Doc 02 R8)
    subscription_id         uuid        NOT NULL,       -- lógica → cmp_subscriptions (Doc 02 R8)
    module_id               uuid        NOT NULL,       -- lógica → cmp_modules (Doc 02 R8)
    coverage_start_at       timestamptz NOT NULL,       -- [start, end) constitution §9.1
    coverage_end_at         timestamptz NOT NULL,
    created_at              timestamptz NOT NULL DEFAULT now(),
    CHECK (coverage_end_at > coverage_start_at)
);

CREATE INDEX IF NOT EXISTS ix_invoice_items_subscription
    ON cmp_billing.invoice_items (subscription_id, coverage_start_at, coverage_end_at);

-- Trazabilidad de anulaciones (constitution §9.4): original ↔ reemplazo.
CREATE TABLE IF NOT EXISTS cmp_billing.invoice_replacements (
    id                      uuid        PRIMARY KEY,    -- InvoiceReplacementId UUID v7 (app)
    original_invoice_id     uuid        NOT NULL REFERENCES cmp_billing.invoices(id),
    replacement_invoice_id  uuid        NOT NULL REFERENCES cmp_billing.invoices(id),
    reason                  text        NOT NULL,
    performed_by            uuid        NOT NULL,       -- lógica → cmp_identity.users
    performed_at            timestamptz NOT NULL DEFAULT now(),
    CHECK (original_invoice_id <> replacement_invoice_id)
);

-- 1:1 por original (Doc 02 §3.5): una factura anulada se reemplaza una sola vez.
CREATE UNIQUE INDEX IF NOT EXISTS ux_invoice_replacements_original
    ON cmp_billing.invoice_replacements (original_invoice_id);

-- ============================================================
-- RLS estricta por company_id (constitution §4.2, Doc 03 §3.2).
-- invoices e invoice_items son multi-tenant; invoice_replacements
-- es trazabilidad administrativa (solo CMP Admin).
-- ============================================================
ALTER TABLE cmp_billing.invoices ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_billing.invoices FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation_invoices ON cmp_billing.invoices;
CREATE POLICY tenant_isolation_invoices
    ON cmp_billing.invoices
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on');

ALTER TABLE cmp_billing.invoice_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_billing.invoice_items FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation_invoice_items ON cmp_billing.invoice_items;
CREATE POLICY tenant_isolation_invoice_items
    ON cmp_billing.invoice_items
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on');

ALTER TABLE cmp_billing.invoice_replacements ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_billing.invoice_replacements FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation_invoice_replacements ON cmp_billing.invoice_replacements;
CREATE POLICY tenant_isolation_invoice_replacements
    ON cmp_billing.invoice_replacements
    USING (original_invoice_id IN (
        SELECT id FROM cmp_billing.invoices
        WHERE company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
        OR current_setting('app.bypass_rls', true) = 'on');

-- Permisos: el rol de aplicación opera vía RLS; el owner (migraciones) administra.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT USAGE ON SCHEMA cmp_billing TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_billing TO cmp_app;
    END IF;
END $$;
