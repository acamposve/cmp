-- ============================================================
-- Migración 0001 — Módulo Modules (Doc 06, Doc 02 §3.3)
-- Esquema cmp_modules: catálogo GLOBAL de plataforma (no multi-tenant,
-- Doc 06 §5.2 nota). Cero campos monetarios (constitution §2.2).
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_modules;

-- ------------------------------------------------------------
-- 1. product_modules (Doc 02 §3.3, Doc 06 §2.2). La referencia a products es
--    LÓGICA por UUID v7 (Doc 02 R8): sin FK física cruzada entre esquemas.
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_modules.product_modules (
    id                      uuid        PRIMARY KEY,    -- ModuleId UUID v7 (app, constitution §24.1)
    product_id              uuid        NOT NULL,       -- lógica → cmp_products.products (Doc 02 R8)
    code                    text        NOT NULL
                            CHECK (code ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),
    name                    text        NOT NULL,
    description             text        NULL,
    is_core                 boolean     NOT NULL DEFAULT false,  -- módulo base incluido (Doc 06 §2.2)
    status                  text        NOT NULL
                            CHECK (status IN ('Active','Deprecated','Retired')),
    created_at              timestamptz NOT NULL DEFAULT now()   -- UTC estricto (§23.5)
);

-- Unicidad (product_code, module_code): ModuleCode único por producto
-- (Doc 06 §2.1 invariante 2).
CREATE UNIQUE INDEX IF NOT EXISTS ux_modules_product_code
    ON cmp_modules.product_modules (product_id, code);
CREATE INDEX IF NOT EXISTS ix_modules_product
    ON cmp_modules.product_modules (product_id);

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
            EXECUTE format('GRANT USAGE ON SCHEMA cmp_modules TO %I', target_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_modules TO %I', target_role);
        END IF;
    END LOOP;
END $$;
