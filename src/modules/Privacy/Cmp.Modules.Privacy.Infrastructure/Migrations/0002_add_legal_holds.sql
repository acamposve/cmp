-- ============================================================
-- Migración 0002 — Bloqueos legales y evidencias de Crypto-Shredding
-- (W4-T2, Doc 13 §4-5). Registro de bloqueos legales previos al
-- shredding (§4.2) y evidencia técnica append-only de ejecución
-- (§4.1 paso 5, §4.3 regla 4). RLS dual (Doc 13 §2.2 regla 3).
-- ============================================================

-- ------------------------------------------------------------
-- 1. legal_holds (Doc 13 §4.2: registro de bloqueos legales)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.legal_holds (
    hold_id                uuid PRIMARY KEY,       -- LegalHoldId UUID v7 (app)
    user_id                uuid NOT NULL,          -- titular (UUID v7, sin PII)
    company_id             uuid NULL,              -- NULL = bloqueo de plataforma
    hold_type              text NOT NULL
                           CHECK (hold_type IN ('SoleRepresentative','SecurityIncidentEvidence','BillingRetention','LitigationAuthority')),
    reason                 text NOT NULL,          -- SIN PII (constitution §14)
    created_at             timestamptz NOT NULL,   -- UTC
    expires_at             timestamptz NULL,       -- NULL = indefinido
    status                 text NOT NULL
                           CHECK (status IN ('Active','Released')),
    released_at            timestamptz NULL,
    released_by_user_id    uuid NULL,
    created_at_ts          timestamptz NOT NULL DEFAULT now(),
    updated_at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_legal_holds_user
    ON cmp_privacy.legal_holds (user_id);

CREATE INDEX IF NOT EXISTS ix_legal_holds_status
    ON cmp_privacy.legal_holds (status);

-- ------------------------------------------------------------
-- 2. shredding_executions (append-only, Doc 13 §4.1 paso 5, §4.3)
--    Evidencia técnica de la ejecución: quién, cuándo, verificación
--    de irrecuperabilidad. Sin PII (solo UUIDs y contadores).
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.shredding_executions (
    execution_id           uuid PRIMARY KEY,       -- ShreddingExecutionId UUID v7 (app)
    user_id                uuid NOT NULL,          -- titular (UUID v7, ya no resoluble)
    request_id             uuid NULL,              -- solicitud que originó la ejecución
    executed_at            timestamptz NOT NULL,   -- UTC
    executed_by_user_id    uuid NOT NULL,
    verification           text NOT NULL
                           CHECK (verification IN ('Verified','Failed')),
    keys_destroyed         integer NOT NULL DEFAULT 0,
    evidence_notes         text NULL,              -- sin PII (Doc 11 §3.1)
    created_at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_shredding_executions_user
    ON cmp_privacy.shredding_executions (user_id);

CREATE INDEX IF NOT EXISTS ix_shredding_executions_recent
    ON cmp_privacy.shredding_executions (executed_at DESC);

-- ------------------------------------------------------------
-- 3. Defensa append-only de shredding_executions (mismo patrón que
--    Doc 11 §2.2 y Doc 13 §2.2): trigger anti-mutación + REVOKE.
--    legal_holds NO es append-only: la liberación actualiza la fila
--    (la evidencia de la retención se conserva, constitution §16.2).
-- ------------------------------------------------------------
CREATE OR REPLACE FUNCTION cmp_privacy.prevent_shredding_execution_mutation()
RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'cmp_privacy: las ejecuciones de shredding son append-only (Doc 13 §4.1)';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_shredding_executions_no_mutation ON cmp_privacy.shredding_executions;
CREATE TRIGGER trg_shredding_executions_no_mutation
    BEFORE UPDATE OR DELETE ON cmp_privacy.shredding_executions
    FOR EACH ROW EXECUTE FUNCTION cmp_privacy.prevent_shredding_execution_mutation();

-- ------------------------------------------------------------
-- 4. RLS dual (Doc 13 §2.2 regla 3, Doc 01 §5.4): mismo patrón que
--    consent_records y data_subject_requests.
-- ------------------------------------------------------------
ALTER TABLE cmp_privacy.legal_holds ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.legal_holds FORCE ROW LEVEL SECURITY;

CREATE POLICY legal_holds_dual ON cmp_privacy.legal_holds
    USING (
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        OR (company_id IS NOT NULL
            AND company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        OR (company_id IS NOT NULL
            AND company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
        OR current_setting('app.bypass_rls', true) = 'on'
    );

ALTER TABLE cmp_privacy.shredding_executions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.shredding_executions FORCE ROW LEVEL SECURITY;

CREATE POLICY shredding_executions_dual ON cmp_privacy.shredding_executions
    USING (
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- ------------------------------------------------------------
-- 5. Permisos de mínimo privilegio (Doc 01 §5.6)
-- ------------------------------------------------------------
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT SELECT, INSERT, UPDATE ON cmp_privacy.legal_holds TO cmp_app;
        GRANT SELECT, INSERT ON cmp_privacy.shredding_executions TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT SELECT, INSERT, UPDATE ON cmp_privacy.legal_holds TO cmp_worker;
        GRANT SELECT, INSERT ON cmp_privacy.shredding_executions TO cmp_worker;
    END IF;
END $$;
