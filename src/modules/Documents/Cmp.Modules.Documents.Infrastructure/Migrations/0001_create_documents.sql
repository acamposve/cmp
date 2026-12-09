-- ============================================================
-- Migración 0001 — Módulo Documents (Doc 12, Doc 02 §3.9)
-- Esquema cmp_documents: SOLO metadatos (cero BYTEA, constitution
-- §13.1); el binario reside exclusivamente en Object Storage S3/MinIO.
-- RLS estricto por company_id (Doc 01 §5, constitution §4.2).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_documents;

-- ------------------------------------------------------------
-- 1. document_metadata (Doc 12 §2.2): metadatos + SHA-256; sin BYTEA.
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_documents.document_metadata (
    id                      uuid        PRIMARY KEY,    -- DocumentId UUID v7 (app)
    company_id              uuid        NOT NULL,       -- discriminador RLS (Doc 01 §5)
    storage_key             text        NOT NULL,       -- clave determinista en S3/MinIO (Doc 12 §2.3)
    file_name               text        NOT NULL,       -- nombre saneado (constitution §13.1)
    file_extension          text        NOT NULL
                            CHECK (file_extension = '.pdf'),            -- PDF exclusivo (§13.2)
    mime_type               text        NOT NULL
                            CHECK (mime_type = 'application/pdf'),      -- PDF exclusivo
    size_bytes              bigint      NOT NULL
                            CHECK (size_bytes > 0 AND size_bytes <= 10485760),  -- 10 MB (§13.2)
    sha256_hash             char(64)    NOT NULL,       -- integridad (constitution §13.1)
    document_type           text        NOT NULL
                            CHECK (document_type IN ('InvoiceOriginal','IncidentEvidence','ConsentEvidence','GeneralCommercial')),
    status                  text        NOT NULL
                            CHECK (status IN ('Active','LogicallyArchived','PhysicallyDeleted')),
    uploaded_by_user_id     uuid        NOT NULL,       -- UUID v7, sin PII (constitution §14)
    created_at              timestamptz NOT NULL,       -- UTC estricto (constitution §23.5)
    archived_at             timestamptz NULL,
    physically_deleted_at   timestamptz NULL,
    physically_deleted_by   uuid        NULL,
    -- Conservación permanente de facturas originales (constitution §13.6):
    -- un InvoiceOriginal jamás puede estar físicamente eliminado.
    CHECK (document_type <> 'InvoiceOriginal' OR status <> 'PhysicallyDeleted')
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_storage_key
    ON cmp_documents.document_metadata (storage_key);
CREATE INDEX IF NOT EXISTS ix_documents_company_created
    ON cmp_documents.document_metadata (company_id, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_documents_type_status
    ON cmp_documents.document_metadata (document_type, status);

-- ------------------------------------------------------------
-- 2. company_storage_quotas (Doc 12 §4.4, constitution §19.5).
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_documents.company_storage_quotas (
    company_id              uuid        PRIMARY KEY,
    quota_limit_bytes       bigint      NOT NULL CHECK (quota_limit_bytes > 0),
    used_bytes              bigint      NOT NULL DEFAULT 0
                            CHECK (used_bytes >= 0),
    last_alert_threshold    text        NOT NULL DEFAULT 'None'
                            CHECK (last_alert_threshold IN ('None','Pct80','Pct95'))
);

-- ------------------------------------------------------------
-- RLS estricto por company_id (Doc 01 §5.4, constitution §4.2).
-- ------------------------------------------------------------
ALTER TABLE cmp_documents.document_metadata ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_documents.document_metadata FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON cmp_documents.document_metadata;
CREATE POLICY tenant_isolation ON cmp_documents.document_metadata
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid);

ALTER TABLE cmp_documents.company_storage_quotas ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_documents.company_storage_quotas FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON cmp_documents.company_storage_quotas;
CREATE POLICY tenant_isolation ON cmp_documents.company_storage_quotas
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid);

-- ------------------------------------------------------------
-- Permisos (tolerante a roles ausentes en Testcontainers).
-- ------------------------------------------------------------
DO $$
DECLARE
    target_role text;
BEGIN
    FOREACH target_role IN ARRAY ARRAY['cmp_app', 'cmp_worker', 'cmp_migrator']
    LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
            EXECUTE format('GRANT USAGE ON SCHEMA cmp_documents TO %I', target_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_documents TO %I', target_role);
        END IF;
    END LOOP;
END $$;
