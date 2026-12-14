-- ============================================================
-- Migración 0001 — Módulos Products y Modules (Doc 06, Doc 02 §3.3)
-- Esquema cmp_products: catálogo GLOBAL de plataforma (no multi-tenant,
-- Doc 06 §5.2 nota). Cero campos monetarios (constitution §2.2).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_products;

-- ------------------------------------------------------------
-- 1. products (Doc 02 §3.3, Doc 06 §2.1): catálogo comercial global.
--    Sin versiones técnicas ni infraestructura (constitution §24.4).
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_products.products (
    id                      uuid        PRIMARY KEY,    -- ProductId UUID v7 (app, constitution §24.1)
    code                    text        NOT NULL
                            CHECK (code ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),  -- p. ej. presencia-web
    name                    text        NOT NULL,
    description             text        NOT NULL DEFAULT '',  -- el dominio normaliza NULL a vacío (Doc 06 §4)
    requires_mfa_by_default boolean     NOT NULL DEFAULT false,     -- constitution §6.2
    status                  text        NOT NULL
                            CHECK (status IN ('Active','Deprecated','Retired')),
    created_at              timestamptz NOT NULL DEFAULT now()      -- UTC estricto (§23.5)
);

-- Unicidad global e inmutabilidad del código (Doc 06 §2.1 invariante 2, I15).
CREATE UNIQUE INDEX IF NOT EXISTS ux_products_code
    ON cmp_products.products (code);

-- ------------------------------------------------------------
-- 2. product_capabilities (Doc 06 §4): gobernanza de capacidades.
-- Toda capacidad nace PendingApproval (Doc 06 §4.3.1 invariante crítico).
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_products.product_capabilities (
    id                      uuid        PRIMARY KEY,    -- CapabilityId UUID v7 (app)
    product_id              uuid        NOT NULL,       -- lógica → cmp_products.products (Doc 02 R8)
    module_id               uuid        NULL,           -- lógica → cmp_modules.product_modules (Doc 02 R8)
    capability_key          text        NOT NULL
                            CHECK (capability_key ~ '^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+)+$'),  -- <product>.<module>.<action> (códigos con guiones)
    name                    text        NOT NULL,
    description             text        NOT NULL DEFAULT '',  -- el dominio normaliza NULL a vacío (Doc 06 §4)
    approval_status         text        NOT NULL
                            CHECK (approval_status IN ('PendingApproval','Approved','Rejected')),
    requested_by_product_id uuid        NULL,           -- propuesta M2M del producto satélite
    reviewed_by_admin_id    uuid        NULL,           -- CMP Admin que decidió (Doc 06 §4.1)
    reviewed_at             timestamptz NULL,
    review_reason           text        NULL,
    -- El rechazo exige motivo (Doc 06 §4.1).
    CHECK (approval_status <> 'Rejected' OR review_reason IS NOT NULL)
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_capabilities_key
    ON cmp_products.product_capabilities (capability_key);
CREATE INDEX IF NOT EXISTS ix_capabilities_product
    ON cmp_products.product_capabilities (product_id, approval_status);

-- ------------------------------------------------------------
-- Permisos (tolerante a roles ausentes en Testcontainers). Catálogo global:
-- sin RLS por tenant (Doc 02 §3.3, Doc 06 §5.2 nota).
-- ------------------------------------------------------------
DO $$
DECLARE
    target_role text;
BEGIN
    FOREACH target_role IN ARRAY ARRAY['cmp_app', 'cmp_worker', 'cmp_migrator']
    LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
            EXECUTE format('GRANT USAGE ON SCHEMA cmp_products TO %I', target_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO %I', target_role);
        END IF;
    END LOOP;
END $$;
