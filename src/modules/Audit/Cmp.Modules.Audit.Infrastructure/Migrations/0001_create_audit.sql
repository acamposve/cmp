-- W2-T1: esquema cmp_audit con tabla particionada append-only y cadena
-- criptográfica (Doc 11 §2.2, §2.4, §4.1, §4.2; constitution §14).
-- Patrón expand-and-contract: esta migración solo EXPANDE.

CREATE SCHEMA IF NOT EXISTS cmp_audit;

-- ============================================================
-- 1. Tabla particionada por rango mensual (Doc 11 §2.2)
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_audit.audit_entries
(
    id                uuid        NOT NULL,
    sequence_number   bigint      NOT NULL,
    occurred_at       timestamptz NOT NULL,
    category          text        NOT NULL,
    actor_type        text        NOT NULL,
    actor_id          uuid        NOT NULL,
    company_id        uuid        NULL,
    operation         text        NOT NULL,
    entity            text        NOT NULL,
    entity_id         uuid        NOT NULL,
    before_state      jsonb       NULL,
    after_state       jsonb       NULL,
    origin_ip         varchar(45) NULL,
    origin_user_agent text        NULL,
    origin_host       text        NOT NULL,
    correlation_id    uuid        NULL,
    previous_hash     char(64)    NOT NULL,
    entry_hash        char(64)    NOT NULL,
    CONSTRAINT pk_audit_entries PRIMARY KEY (id, occurred_at),
    CONSTRAINT ck_audit_entries_sequence CHECK (sequence_number >= 1),
    CONSTRAINT ck_audit_entries_category CHECK (category IN
        ('Identity', 'Users', 'Authorization', 'Commercial', 'Billing', 'Licenses', 'Security', 'System')),
    CONSTRAINT ck_audit_entries_actor_type CHECK (actor_type IN ('User', 'Process', 'System')),
    CONSTRAINT ck_audit_entries_previous_hash CHECK (previous_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_audit_entries_entry_hash CHECK (entry_hash ~ '^[0-9a-f]{64}$')
) PARTITION BY RANGE (occurred_at);

-- Índices de consulta (Doc 11 §2.2). Los UNIQUE sobre tabla particionada
-- incluyen la clave de particionamiento; la consecutividad estricta la
-- garantiza el advisory lock (§2.4) y la verifica el job de cadena (§4.3).
CREATE INDEX IF NOT EXISTS ix_audit_occurred_at
    ON cmp_audit.audit_entries (occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_category_occurred_at
    ON cmp_audit.audit_entries (category, occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_company_occurred_at
    ON cmp_audit.audit_entries (company_id, occurred_at);
CREATE INDEX IF NOT EXISTS ix_audit_entity
    ON cmp_audit.audit_entries (entity, entity_id);
CREATE INDEX IF NOT EXISTS ix_audit_actor
    ON cmp_audit.audit_entries (actor_type, actor_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_audit_sequence
    ON cmp_audit.audit_entries (sequence_number, occurred_at);
CREATE UNIQUE INDEX IF NOT EXISTS ux_audit_entry_hash
    ON cmp_audit.audit_entries (entry_hash, occurred_at);

-- ============================================================
-- 2. Particiones iniciales: mes actual + 3 siguientes (Doc 11 §2.2)
--    (creadas por el helper de particiones; el job AuditPartitionManager
--    del Worker las verifica y extiende en cada arranque)
-- ============================================================
DO $$
DECLARE
    partition_start date;
    partition_end   date;
    partition_name  text;
    month_offset    int;
BEGIN
    FOR month_offset IN 0..3 LOOP
        partition_start := date_trunc('month', CURRENT_DATE) + make_interval(months => month_offset);
        partition_end   := partition_start + interval '1 month';
        partition_name  := 'audit_entries_' || to_char(partition_start, 'YYYY') || '_' || to_char(partition_start, 'MM');

        IF NOT EXISTS (
            SELECT 1 FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'cmp_audit' AND c.relname = partition_name) THEN
            EXECUTE format(
                'CREATE TABLE IF NOT EXISTS cmp_audit.%I PARTITION OF cmp_audit.audit_entries FOR VALUES FROM (%L) TO (%L)',
                partition_name, partition_start, partition_end);
        END IF;
    END LOOP;
END $$;

-- ============================================================
-- 3. Cabeza de cadena (Doc 11 §2.4): última secuencia y hash, actualizada
--    en la misma transacción de inserción bajo pg_advisory_xact_lock.
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_audit.audit_chain_heads
(
    id                smallint    NOT NULL DEFAULT 1,
    last_sequence     bigint      NOT NULL DEFAULT 0,
    last_entry_hash   char(64)    NOT NULL,
    updated_at        timestamptz NOT NULL,
    CONSTRAINT pk_audit_chain_heads PRIMARY KEY (id),
    CONSTRAINT ck_audit_chain_heads_single_row CHECK (id = 1)
);

-- Fila única de cabeza; el hash génesis se fija en el despliegue inicial
-- (Doc 11 §2.3: constante y conocido, punto de partida determinista).
-- GenesisHash = SHA-256("CMP-AUDIT-CHAIN-v1-GENESIS")
--             = 6b061dddaacb326df3e91e759dfacd451e5c39954801fc76864c5234b2fdd685
INSERT INTO cmp_audit.audit_chain_heads (id, last_sequence, last_entry_hash, updated_at)
VALUES (1, 0, '6b061dddaacb326df3e91e759dfacd451e5c39954801fc76864c5234b2fdd685', now())
ON CONFLICT (id) DO NOTHING;

-- ============================================================
-- 3bis. Checkpoints de verificación (Doc 11 §4.3 y §6.2): último
--    sequence_number verificado en verde con su hash anclado. La purga por
--    DETACH PARTITION solo procede con checkpoint anclado (regla 1b) y la
--    verificación completa valida que el primer bloque vivo encadena contra
--    el checkpoint del último bloque purgado (regla 2).
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_audit.chain_checkpoints
(
    partition_name   text        NOT NULL,   -- p. ej. audit_entries_2026_12
    last_sequence    bigint      NOT NULL,
    last_entry_hash  char(64)    NOT NULL,
    verified_at      timestamptz NOT NULL,
    CONSTRAINT pk_audit_chain_checkpoints PRIMARY KEY (partition_name)
);

-- ============================================================
-- 4. Defensa en profundidad append-only (Doc 11 §4.1, §4.2)
-- ============================================================
-- Capa 1: permisos PostgreSQL (INSERT únicamente para roles de aplicación).
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        REVOKE UPDATE, DELETE, TRUNCATE ON cmp_audit.audit_entries FROM cmp_app;
        GRANT INSERT, SELECT ON cmp_audit.audit_entries TO cmp_app;
        GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO cmp_app;
        GRANT INSERT, SELECT, UPDATE ON cmp_audit.chain_checkpoints TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        REVOKE UPDATE, DELETE, TRUNCATE ON cmp_audit.audit_entries FROM cmp_worker;
        GRANT INSERT, SELECT ON cmp_audit.audit_entries TO cmp_worker;
        GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO cmp_worker;
        GRANT INSERT, SELECT, UPDATE ON cmp_audit.chain_checkpoints TO cmp_worker;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_migrator') THEN
        REVOKE UPDATE, DELETE, TRUNCATE ON cmp_audit.audit_entries FROM cmp_migrator;
        GRANT INSERT, SELECT ON cmp_audit.audit_entries TO cmp_migrator;
    END IF;
END $$;

ALTER DEFAULT PRIVILEGES IN SCHEMA cmp_audit REVOKE ALL ON TABLES FROM PUBLIC;

-- Capa 2: trigger BEFORE UPDATE OR DELETE (Doc 11 §4.2). Aunque un rol
-- adquiriera el privilegio, cualquier mutación aborta con ERRCODE 42501.
CREATE OR REPLACE FUNCTION cmp_audit.forbid_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'cmp_audit.audit_entries is strictly append-only: % blocked on id %',
        TG_OP, OLD.id
        USING ERRCODE = '42501';
END;
$$;

DROP TRIGGER IF EXISTS trg_audit_entries_append_only ON cmp_audit.audit_entries;
CREATE TRIGGER trg_audit_entries_append_only
    BEFORE UPDATE OR DELETE ON cmp_audit.audit_entries
    FOR EACH ROW EXECUTE FUNCTION cmp_audit.forbid_mutation();

DROP TRIGGER IF EXISTS trg_audit_entries_no_truncate ON cmp_audit.audit_entries;
CREATE TRIGGER trg_audit_entries_no_truncate
    BEFORE TRUNCATE ON cmp_audit.audit_entries
    FOR EACH STATEMENT EXECUTE FUNCTION cmp_audit.forbid_mutation();

-- ============================================================
-- 5. Row-Level Security (Doc 11 §2.2: tabla global; lectura por empresa
--    para Company Administrator y lectura global auditada para CMP Admin)
-- ============================================================
ALTER TABLE cmp_audit.audit_entries ENABLE ROW LEVEL SECURITY;

-- Lectura: la fila es visible si pertenece a la empresa del contexto, o si el
-- bypass de plataforma está activo (CMP Admin, siempre auditado, Doc 11 §5).
CREATE POLICY audit_entries_tenant_read ON cmp_audit.audit_entries
    FOR SELECT
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- Escritura: la auditoría es global (Doc 11 §2.4 regla 5); cualquier actor
-- autenticado del rol de aplicación puede insertar (con company_id opcional).
CREATE POLICY audit_entries_insert ON cmp_audit.audit_entries
    FOR INSERT
    WITH CHECK (true);
