-- ============================================================
-- Migración 0002 — Motor de estado comercial (W3-T5, Doc 08 §5)
-- Fotografía diaria por empresa: clave de idempotencia
-- (evaluation_date, company_id). RLS estricto por company_id.
-- ============================================================

CREATE TABLE IF NOT EXISTS cmp_billing.commercial_status_evaluations (
    id                           uuid        PRIMARY KEY,    -- CommercialStatusEvaluationId UUID v7 (app)
    company_id                   uuid        NOT NULL,       -- lógica → cmp_companies (Doc 02 R8)
    evaluation_date              date        NOT NULL,       -- día comercial (Zona Horaria Comercial Oficial)
    status                       text        NOT NULL
                                 CHECK (status IN ('EnMora','Pendiente','AlDia','SinActividad')),
    overdue_unpaid_invoices      integer     NOT NULL CHECK (overdue_unpaid_invoices >= 0),
    pending_not_due_invoices     integer     NOT NULL CHECK (pending_not_due_invoices >= 0),
    has_active_commercial_activity boolean   NOT NULL,
    threshold_exceeded           boolean     NOT NULL,
    last_evaluated_at            timestamptz NOT NULL,
    CONSTRAINT ux_commercial_status_evaluations_company_date
        UNIQUE (company_id, evaluation_date)
);

ALTER TABLE cmp_billing.commercial_status_evaluations ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_billing.commercial_status_evaluations FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation_commercial_status_evaluations
    ON cmp_billing.commercial_status_evaluations;
CREATE POLICY tenant_isolation_commercial_status_evaluations
    ON cmp_billing.commercial_status_evaluations
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on')
    WITH CHECK (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on');

-- Permisos: la API evalúa bajo RLS; el Worker de mora necesita acceso al
-- esquema para leer facturas y persistir la fotografía/evaluaciones.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT USAGE ON SCHEMA cmp_billing TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_billing.commercial_status_evaluations TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_billing TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT USAGE ON SCHEMA cmp_billing TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_billing TO cmp_worker;
    END IF;
END $$;
