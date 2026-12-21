-- ============================================================
-- Migración 0001 — Módulo Privacy (W4-T1, Doc 13 §2)
-- Consentimientos (append-only) y solicitudes de titulares
-- ARCO/GDPR con SLA. Tablas multi-tenant por company_id (nullable)
-- con política RLS DUAL (Doc 13 §2.2 regla 3, Doc 01 §5.4).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_privacy;

-- ------------------------------------------------------------
-- 1. consent_records (Doc 13 §2.2)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.consent_records (
    consent_id             uuid PRIMARY KEY,       -- ConsentId UUID v7 (app)
    user_id                uuid NOT NULL,          -- UserId UUID v7 (sin PII, constitution §14)
    company_id             uuid NULL,              -- NULL = consentimiento de plataforma
    purpose                text NOT NULL,          -- código de finalidad
    legal_basis            text NOT NULL
                           CHECK (legal_basis IN ('Consent','Contract','LegalObligation','LegitimateInterest')),
    text_version           text NOT NULL,          -- versión EXACTA del texto aceptado
    granted_at             timestamptz NOT NULL,   -- UTC estricto (constitution §23.5)
    origin                 jsonb NULL,             -- {ip, ua}: dato técnico de prueba, no PII de contacto
    status                 text NOT NULL
                           CHECK (status IN ('Active','Revoked')),
    revoked_at             timestamptz NULL,
    evidence_document_id   uuid NULL,              -- FK lógica a cmp_documents (Doc 12)
    created_at             timestamptz NOT NULL DEFAULT now(),
    updated_at             timestamptz NOT NULL DEFAULT now()
);

-- Un consentimiento VIGENTE por (usuario, finalidad) (Doc 13 §2.2).
CREATE UNIQUE INDEX IF NOT EXISTS ux_consent_user_purpose
    ON cmp_privacy.consent_records (user_id, purpose)
    WHERE status = 'Active';

CREATE INDEX IF NOT EXISTS ix_consent_records_user
    ON cmp_privacy.consent_records (user_id);

CREATE INDEX IF NOT EXISTS ix_consent_records_company
    ON cmp_privacy.consent_records (company_id)
    WHERE company_id IS NOT NULL;

-- ------------------------------------------------------------
-- 2. consent_transitions (append-only, Doc 13 §2.2)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.consent_transitions (
    transition_id          uuid PRIMARY KEY,       -- UUID v7 (app)
    consent_id             uuid NOT NULL,          -- FK a consent_records
    from_status            text NULL,
    to_status              text NOT NULL
                           CHECK (to_status IN ('Granted','Revoked','Renewed')),
    occurred_at            timestamptz NOT NULL,   -- UTC
    text_version           text NOT NULL,
    origin                 jsonb NULL,
    evidence_document_id   uuid NULL,
    reason_code            text NULL
);

CREATE INDEX IF NOT EXISTS ix_consent_transitions_consent
    ON cmp_privacy.consent_transitions (consent_id, occurred_at);

-- ------------------------------------------------------------
-- 3. data_subject_requests (Doc 13 §2.3)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.data_subject_requests (
    request_id             uuid PRIMARY KEY,       -- DataSubjectRequestId UUID v7 (app)
    user_id                uuid NOT NULL,          -- titular (UUID v7, sin PII)
    company_id             uuid NULL,              -- NULL = solicitud de plataforma
    request_type           text NOT NULL
                           CHECK (request_type IN ('Access','Rectification','Erasure','Anonymization','ConsentRevocation')),
    status                 text NOT NULL
                           CHECK (status IN ('Submitted','InReview','PendingApproval','Completed','Rejected')),
    assigned_to_user_id    uuid NULL,              -- responsable asignado
    submitted_at           timestamptz NOT NULL,   -- UTC
    due_at                 timestamptz NOT NULL,   -- plazo legal configurable (constitution §25.5)
    resolved_at            timestamptz NULL,
    resolution_notes       text NULL,              -- SIN PII (sanitizado en aplicación)
    created_at             timestamptz NOT NULL DEFAULT now(),
    updated_at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_dsr_user
    ON cmp_privacy.data_subject_requests (user_id);

CREATE INDEX IF NOT EXISTS ix_dsr_company
    ON cmp_privacy.data_subject_requests (company_id)
    WHERE company_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_dsr_open_sla
    ON cmp_privacy.data_subject_requests (due_at)
    WHERE status NOT IN ('Completed','Rejected');

-- ------------------------------------------------------------
-- 4. request_transitions (append-only, Doc 13 §2.3)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_privacy.request_transitions (
    transition_id          uuid PRIMARY KEY,       -- UUID v7 (app)
    request_id             uuid NOT NULL,          -- FK a data_subject_requests
    kind                   text NOT NULL
                           CHECK (kind IN ('Submitted','Assigned','StatusChanged','PendingApproval','Completed','Rejected')),
    from_status            text NULL,
    to_status              text NULL,
    assigned_to_user_id    uuid NULL,
    actor_id               uuid NOT NULL,
    occurred_at            timestamptz NOT NULL,   -- UTC
    notes                  text NULL               -- sin PII (sanitizado en aplicación)
);

CREATE INDEX IF NOT EXISTS ix_request_transitions_request
    ON cmp_privacy.request_transitions (request_id, occurred_at);

-- ------------------------------------------------------------
-- 5. Defensa append-only (mismo patrón que Doc 11 §2.2): el historial
--    de consentimientos y solicitudes es la fuente de verdad; REVOKE
--    UPDATE/DELETE + trigger de protección.
-- ------------------------------------------------------------
CREATE OR REPLACE FUNCTION cmp_privacy.prevent_transition_mutation()
RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'cmp_privacy: las transiciones son append-only (Doc 13 §2.2)';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_consent_transitions_no_mutation ON cmp_privacy.consent_transitions;
CREATE TRIGGER trg_consent_transitions_no_mutation
    BEFORE UPDATE OR DELETE ON cmp_privacy.consent_transitions
    FOR EACH ROW EXECUTE FUNCTION cmp_privacy.prevent_transition_mutation();

DROP TRIGGER IF EXISTS trg_request_transitions_no_mutation ON cmp_privacy.request_transitions;
CREATE TRIGGER trg_request_transitions_no_mutation
    BEFORE UPDATE OR DELETE ON cmp_privacy.request_transitions
    FOR EACH ROW EXECUTE FUNCTION cmp_privacy.prevent_transition_mutation();

-- ------------------------------------------------------------
-- 6. RLS dual (Doc 13 §2.2 regla 3, Doc 01 §5.4):
--    (a) Titular autenticado sobre sus PROPIOS registros (incluye
--        company_id IS NULL: consentimientos de plataforma).
--    (b) Company Administrator únicamente sobre su empresa
--        (EXCLUYE explícitamente company_id IS NULL).
--    (c) Privacy Administrator / plataforma: bypass auditado
--        (app.bypass_rls = 'on', Doc 01 §5.4).
-- ------------------------------------------------------------
ALTER TABLE cmp_privacy.consent_records ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.consent_records FORCE ROW LEVEL SECURITY;

CREATE POLICY consent_records_dual_access ON cmp_privacy.consent_records
    USING (
        -- (a) Titular: sus propios registros, de empresa o de plataforma.
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        -- (b) Company Administrator: solo su empresa, nunca registros de plataforma.
        OR (company_id IS NOT NULL
            AND company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
        -- (c) Bypass de plataforma (Privacy Admin / CMP Admin), auditado aguas arriba.
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
        OR (company_id IS NOT NULL
            AND company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
        OR current_setting('app.bypass_rls', true) = 'on'
    );

ALTER TABLE cmp_privacy.consent_transitions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.consent_transitions FORCE ROW LEVEL SECURITY;

CREATE POLICY consent_transitions_dual ON cmp_privacy.consent_transitions
    USING (
        EXISTS (
            SELECT 1 FROM cmp_privacy.consent_records cr
            WHERE cr.consent_id = consent_transitions.consent_id
              AND (
                  cr.user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
                  OR (cr.company_id IS NOT NULL
                      AND cr.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
                  OR current_setting('app.bypass_rls', true) = 'on'
              )
        )
    )
    WITH CHECK (
        EXISTS (
            SELECT 1 FROM cmp_privacy.consent_records cr
            WHERE cr.consent_id = consent_transitions.consent_id
              AND (
                  cr.user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
                  OR (cr.company_id IS NOT NULL
                      AND cr.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
                  OR current_setting('app.bypass_rls', true) = 'on'
              )
        )
    );

ALTER TABLE cmp_privacy.data_subject_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.data_subject_requests FORCE ROW LEVEL SECURITY;

CREATE POLICY data_subject_requests_dual ON cmp_privacy.data_subject_requests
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

ALTER TABLE cmp_privacy.request_transitions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_privacy.request_transitions FORCE ROW LEVEL SECURITY;

CREATE POLICY request_transitions_dual ON cmp_privacy.request_transitions
    USING (
        EXISTS (
            SELECT 1 FROM cmp_privacy.data_subject_requests dsr
            WHERE dsr.request_id = request_transitions.request_id
              AND (
                  dsr.user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
                  OR (dsr.company_id IS NOT NULL
                      AND dsr.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
                  OR current_setting('app.bypass_rls', true) = 'on'
              )
        )
    )
    WITH CHECK (
        EXISTS (
            SELECT 1 FROM cmp_privacy.data_subject_requests dsr
            WHERE dsr.request_id = request_transitions.request_id
              AND (
                  dsr.user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid
                  OR (dsr.company_id IS NOT NULL
                      AND dsr.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid)
                  OR current_setting('app.bypass_rls', true) = 'on'
              )
        )
    );

-- ------------------------------------------------------------
-- 7. Permisos de mínimo privilegio (Doc 01 §5.6)
-- ------------------------------------------------------------
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT USAGE ON SCHEMA cmp_privacy TO cmp_app;
        GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_privacy TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT USAGE ON SCHEMA cmp_privacy TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_privacy TO cmp_worker;
    END IF;
END $$;
