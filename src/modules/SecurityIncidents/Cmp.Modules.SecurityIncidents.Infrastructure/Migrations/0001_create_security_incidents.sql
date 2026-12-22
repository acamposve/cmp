-- =============================================================================
-- W4-T3: Módulo SecurityIncidents (Doc 14 §4-5, constitution §18)
-- Esquema cmp_security: incidentes (permanentes), cronología append-only,
-- señales de detección (retención 90d) y acciones de contención.
-- =============================================================================

CREATE SCHEMA IF NOT EXISTS cmp_security;

-- ==== Incidentes (retención PERMANENTE, constitution §18.1) ==================
CREATE TABLE IF NOT EXISTS cmp_security.incidents (
    id                   uuid PRIMARY KEY,
    title                varchar(2000) NOT NULL,
    severity             varchar(20)   NOT NULL CHECK (severity IN ('Low', 'Medium', 'High', 'Critical')),
    status               varchar(20)   NOT NULL DEFAULT 'Detectado'
                         CHECK (status IN ('Detectado', 'EnInvestigacion', 'EnMitigacion', 'Resuelto', 'Cerrado')),
    source               varchar(40)   NOT NULL CHECK (source IN ('AutomatedDetection', 'AuditChainVerification', 'DocumentIntegrityCheck', 'ManualReport')),
    affected_company_id  uuid          NULL,
    dedupe_key           varchar(120)  NULL,
    assigned_to_user_id  uuid          NULL,
    detected_at          timestamptz   NOT NULL,
    resolved_at          timestamptz   NULL,
    closed_at            timestamptz   NULL,
    post_mortem_notes    varchar(2000) NULL,
    row_version          bytea         NOT NULL DEFAULT ''::bytea,
    CONSTRAINT ck_incidents_close_order CHECK (
        (closed_at IS NULL OR resolved_at IS NOT NULL)
        AND (resolved_at IS NULL OR resolved_at >= detected_at)
    )
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_incidents_dedupe ON cmp_security.incidents (dedupe_key) WHERE dedupe_key IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_incidents_status   ON cmp_security.incidents (status);
CREATE INDEX IF NOT EXISTS ix_incidents_severity ON cmp_security.incidents (severity);
CREATE INDEX IF NOT EXISTS ix_incidents_company  ON cmp_security.incidents (affected_company_id);

-- Cronología append-only: INSERT-only (trigger anti-mutación, patrón Doc 11).
CREATE TABLE IF NOT EXISTS cmp_security.incident_timeline (
    entry_id    uuid PRIMARY KEY,
    incident_id uuid        NOT NULL REFERENCES cmp_security.incidents (id) ON DELETE CASCADE,
    occurred_at timestamptz NOT NULL,
    actor_id    uuid        NOT NULL,
    entry       varchar(2000) NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_incident_timeline_incident ON cmp_security.incident_timeline (incident_id, occurred_at);

-- Acciones y evidencias: arrays nativos de PostgreSQL en la propia fila.
ALTER TABLE cmp_security.incidents ADD COLUMN IF NOT EXISTS actions text[] NOT NULL DEFAULT '{}';
ALTER TABLE cmp_security.incidents ADD COLUMN IF NOT EXISTS evidence_document_ids uuid[] NOT NULL DEFAULT '{}';

-- ==== Señales de detección (retención 90d, constitution §18.1) ===============
CREATE TABLE IF NOT EXISTS cmp_security.detection_signals (
    id             uuid PRIMARY KEY,
    signal_type    varchar(80) NOT NULL,
    actor_key      varchar(80) NOT NULL,
    company_id     uuid        NULL,
    user_id        uuid        NULL,
    occurred_at    timestamptz NOT NULL,
    correlation_id uuid        NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_signals_type_time ON cmp_security.detection_signals (signal_type, occurred_at);
CREATE INDEX IF NOT EXISTS ix_signals_actor ON cmp_security.detection_signals (signal_type, actor_key, occurred_at);

-- ==== Acciones de contención (evidencia append-only, Doc 14 §3.4) ============
CREATE TABLE IF NOT EXISTS cmp_security.containment_actions (
    id          uuid PRIMARY KEY,
    incident_id uuid        NOT NULL REFERENCES cmp_security.incidents (id) ON DELETE CASCADE,
    action_type varchar(40) NOT NULL CHECK (action_type IN ('RateLimitIp', 'RevokeSession', 'BlockEndpoint', 'RevokeCredential', 'BlockSession')),
    target_key  varchar(80) NOT NULL,
    company_id  uuid        NULL,
    applied     boolean     NOT NULL DEFAULT false,
    created_at  timestamptz NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_containment_incident ON cmp_security.containment_actions (incident_id);

-- ==== Triggers anti-mutación (append-only, patrón Doc 11 §4) =================
CREATE OR REPLACE FUNCTION cmp_security.prevent_timeline_mutation()
RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'incident_timeline es append-only (constitution §18): UPDATE/DELETE prohibidos';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER prevent_incident_timeline_mutation
    BEFORE UPDATE OR DELETE ON cmp_security.incident_timeline
    FOR EACH ROW EXECUTE FUNCTION cmp_security.prevent_timeline_mutation();

CREATE OR REPLACE FUNCTION cmp_security.prevent_signals_mutation()
RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'detection_signals es append-only: solo INSERT y purga del Worker';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER prevent_detection_signals_mutation
    BEFORE UPDATE OR DELETE ON cmp_security.detection_signals
    FOR EACH ROW EXECUTE FUNCTION cmp_security.prevent_signals_mutation();

-- ==== RLS (Doc 14 §5.2): incidentes solo CMP Admin (bypass auditado) =========
ALTER TABLE cmp_security.incidents ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_security.incident_timeline ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_security.detection_signals ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_security.containment_actions ENABLE ROW LEVEL SECURITY;

-- Incidentes: acceso exclusivo de plataforma (bypass auditado); ninguna empresa
-- consulta incidentes directamente (Doc 14 §4.1 regla 4).
CREATE POLICY incidents_bypass_only ON cmp_security.incidents
    FOR ALL USING (current_setting('app.bypass_rls', true) = 'on');

CREATE POLICY incident_timeline_bypass_only ON cmp_security.incident_timeline
    FOR ALL USING (current_setting('app.bypass_rls', true) = 'on');

CREATE POLICY detection_signals_bypass_only ON cmp_security.detection_signals
    FOR ALL USING (current_setting('app.bypass_rls', true) = 'on');

CREATE POLICY containment_actions_bypass_only ON cmp_security.containment_actions
    FOR ALL USING (current_setting('app.bypass_rls', true) = 'on');

-- ==== Grants (mínimo privilegio, patrón Doc 11 §6) ===========================
REVOKE ALL ON cmp_security.incidents FROM PUBLIC;
REVOKE ALL ON cmp_security.incident_timeline FROM PUBLIC;
REVOKE ALL ON cmp_security.detection_signals FROM PUBLIC;
REVOKE ALL ON cmp_security.containment_actions FROM PUBLIC;

GRANT SELECT, INSERT, UPDATE ON cmp_security.incidents TO cmp_app, cmp_worker;
GRANT SELECT, INSERT ON cmp_security.incident_timeline TO cmp_app, cmp_worker;
GRANT SELECT, INSERT, DELETE ON cmp_security.detection_signals TO cmp_worker;
GRANT SELECT, INSERT ON cmp_security.detection_signals TO cmp_app;
GRANT SELECT, INSERT ON cmp_security.containment_actions TO cmp_app, cmp_worker;
