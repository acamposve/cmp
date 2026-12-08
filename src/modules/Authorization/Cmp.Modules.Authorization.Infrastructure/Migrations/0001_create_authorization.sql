-- W1-T5: esquema cmp_authorization con RLS (Doc 05, Doc 02 §3.9bis).
-- Patrón expand-and-contract: esta migración solo EXPANDE (crea tablas, índices
-- y políticas RLS); nunca destruye datos ni columnas en el mismo despliegue.

CREATE SCHEMA IF NOT EXISTS cmp_authorization;

-- ============================================================
-- 1. Tablas (expand)
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_authorization.roles
(
    id          uuid        NOT NULL,
    company_id  uuid        NULL, -- NULL = rol estándar de plataforma; NOT NULL = personalizado
    name        varchar(100) NOT NULL,
    created_at  timestamptz NOT NULL,
    CONSTRAINT pk_roles PRIMARY KEY (id),
    CONSTRAINT ck_roles_is_standard CHECK ((company_id IS NULL) OR (company_id IS NOT NULL))
);

CREATE TABLE IF NOT EXISTS cmp_authorization.role_permissions
(
    id             uuid         NOT NULL,
    role_id        uuid         NOT NULL,
    permission_key varchar(200) NOT NULL,
    created_at     timestamptz  NOT NULL,
    CONSTRAINT pk_role_permissions PRIMARY KEY (id),
    CONSTRAINT fk_role_permissions_role FOREIGN KEY (role_id)
        REFERENCES cmp_authorization.roles (id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS cmp_authorization.membership_product_roles
(
    id            uuid        NOT NULL,
    membership_id uuid        NOT NULL, -- lógica → cmp_identity.company_memberships
    company_id    uuid        NOT NULL, -- lógica → cmp_companies
    product_id    uuid        NOT NULL, -- lógica → cmp_products (incluye cmp-platform)
    role_id       uuid        NOT NULL,
    created_at    timestamptz NOT NULL,
    CONSTRAINT pk_membership_product_roles PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS cmp_authorization.membership_permission_overrides
(
    id                 uuid         NOT NULL,
    membership_id      uuid         NOT NULL, -- lógica → cmp_identity.company_memberships
    company_id         uuid         NOT NULL, -- lógica → cmp_companies
    permission_key     varchar(200) NOT NULL,
    effect             smallint     NOT NULL, -- 1 = Allow, 2 = Deny
    expires_at         timestamptz  NULL,     -- NULL = permanente
    granted_by_user_id uuid         NOT NULL, -- lógica → cmp_identity.users
    created_at         timestamptz  NOT NULL,
    CONSTRAINT pk_membership_permission_overrides PRIMARY KEY (id),
    CONSTRAINT ck_overrides_effect CHECK (effect IN (1, 2))
);

-- ============================================================
-- 2. Índices (Doc 02 §3.9bis)
-- ============================================================
CREATE UNIQUE INDEX IF NOT EXISTS ux_roles_company_name
    ON cmp_authorization.roles (COALESCE(company_id, '00000000-0000-0000-0000-000000000000'::uuid), name);
CREATE INDEX IF NOT EXISTS ix_role_permissions_role
    ON cmp_authorization.role_permissions (role_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_role_permissions_role_permission
    ON cmp_authorization.role_permissions (role_id, permission_key);
CREATE UNIQUE INDEX IF NOT EXISTS ux_membership_product_roles_membership_product
    ON cmp_authorization.membership_product_roles (membership_id, product_id);
CREATE INDEX IF NOT EXISTS ix_membership_product_roles_company
    ON cmp_authorization.membership_product_roles (company_id);
CREATE INDEX IF NOT EXISTS ix_membership_overrides_membership_permission
    ON cmp_authorization.membership_permission_overrides (membership_id, permission_key);
CREATE INDEX IF NOT EXISTS ix_membership_permission_overrides_company
    ON cmp_authorization.membership_permission_overrides (company_id);

-- ============================================================
-- 3. Row-Level Security (Doc 01 §5.6, Doc 05 §5.2)
-- ============================================================

-- roles: los estándar (company_id IS NULL) son legibles por todos; los
-- personalizados solo por su empresa (o bypass de plataforma).
ALTER TABLE cmp_authorization.roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_authorization.roles FORCE ROW LEVEL SECURITY;

CREATE POLICY roles_tenant_isolation ON cmp_authorization.roles
    USING (
        company_id IS NULL
        OR company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- role_permissions: hereda el aislamiento vía FK a roles (JOIN en consultas);
-- RLS estricto por empresa propietaria del rol.
ALTER TABLE cmp_authorization.role_permissions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_authorization.role_permissions FORCE ROW LEVEL SECURITY;

CREATE POLICY role_permissions_tenant_isolation ON cmp_authorization.role_permissions
    USING (
        EXISTS (
            SELECT 1 FROM cmp_authorization.roles r
            WHERE r.id = role_permissions.role_id
              AND (r.company_id IS NULL
                   OR r.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                   OR current_setting('app.bypass_rls', true) = 'on')
        )
    )
    WITH CHECK (
        EXISTS (
            SELECT 1 FROM cmp_authorization.roles r
            WHERE r.id = role_permissions.role_id
              AND (r.company_id IS NULL
                   OR r.company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                   OR current_setting('app.bypass_rls', true) = 'on')
        )
    );

-- membership_product_roles: RLS estricto por empresa (Doc 05 §5.2).
ALTER TABLE cmp_authorization.membership_product_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_authorization.membership_product_roles FORCE ROW LEVEL SECURITY;

CREATE POLICY membership_product_roles_tenant_isolation ON cmp_authorization.membership_product_roles
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- membership_permission_overrides: RLS estricto por empresa (Doc 05 §5.2).
ALTER TABLE cmp_authorization.membership_permission_overrides ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_authorization.membership_permission_overrides FORCE ROW LEVEL SECURITY;

CREATE POLICY membership_permission_overrides_tenant_isolation ON cmp_authorization.membership_permission_overrides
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
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.roles TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.role_permissions TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.membership_product_roles TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.membership_permission_overrides TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.roles TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.role_permissions TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.membership_product_roles TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_authorization.membership_permission_overrides TO cmp_worker;
    END IF;
END $$;
