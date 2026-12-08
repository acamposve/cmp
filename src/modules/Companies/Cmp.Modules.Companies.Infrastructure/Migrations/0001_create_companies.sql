-- W1-T1: tabla cmp_companies.companies con RLS (Doc 03 §2.1, Doc 01 §5.6).
-- Patrón expand-and-contract: esta migración solo EXPANDE (crea tabla, índices y
-- políticas RLS); nunca destruye datos ni columnas en el mismo despliegue.

CREATE SCHEMA IF NOT EXISTS cmp_companies;

-- ============================================================
-- 1. Tabla (expand)
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_companies.companies
(
    id                 uuid        NOT NULL,
    company_id         uuid        NOT NULL,
    tax_identification varchar(20) NOT NULL,
    legal_name         varchar(200) NOT NULL,
    trade_name         varchar(200) NOT NULL,
    country            varchar(2)  NOT NULL,
    address            varchar(200) NOT NULL,
    phone              varchar(16) NOT NULL,
    contact_email      varchar(254) NOT NULL,
    status             smallint    NOT NULL,
    registered_at      timestamptz NOT NULL,
    suspended_at       timestamptz NULL,
    deactivated_at     timestamptz NULL,
    CONSTRAINT pk_companies PRIMARY KEY (id),
    CONSTRAINT ck_companies_country CHECK (country ~ '^[A-Z]{2}$'),
    CONSTRAINT ck_companies_status CHECK (status IN (1, 2, 3))
);

-- ============================================================
-- 2. Índices
-- ============================================================
CREATE UNIQUE INDEX IF NOT EXISTS ux_companies_tax_identification
    ON cmp_companies.companies (tax_identification);
CREATE INDEX IF NOT EXISTS ix_companies_company_id
    ON cmp_companies.companies (company_id);

-- ============================================================
-- 3. Row-Level Security (Doc 01 §5.6, política estándar)
-- ============================================================
ALTER TABLE cmp_companies.companies ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_companies.companies FORCE ROW LEVEL SECURITY;

-- Política estándar: la fila es visible solo si company_id coincide con el
-- contexto de la transacción, o si el bypass de plataforma está activo.
CREATE POLICY companies_tenant_isolation ON cmp_companies.companies
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- ============================================================
-- 4. Permisos de mínimo privilegio (Doc 01 §5.6)
-- ============================================================
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_companies.companies TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_companies.companies TO cmp_worker;
    END IF;
END $$;
