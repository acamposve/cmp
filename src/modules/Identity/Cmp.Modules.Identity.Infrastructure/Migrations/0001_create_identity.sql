-- W1-T3: esquema cmp_identity (Doc 04 §2, Doc 01 §5.6). Patrón expand-and-contract:
-- esta migración solo EXPANDE (crea tablas, índices y políticas RLS).
-- Tablas GLOBALES sin RLS: users, user_mfa_factors, user_sessions, refresh_tokens.
-- Tablas MULTI-TENANT con RLS: company_memberships, invitations (Doc 02 §3.2).

-- ============================================================
-- 0. Esquema
-- ============================================================
CREATE SCHEMA IF NOT EXISTS cmp_identity;

-- ============================================================
-- 1. Tablas globales de identidad (sin RLS, Doc 04 §2.1)
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_identity.users
(
    id                      uuid        NOT NULL,
    email_hash              bytea       NOT NULL,
    email_ciphertext        bytea       NULL,
    email_key_id            varchar(64) NOT NULL,
    display_name_ciphertext bytea       NULL,
    display_name_key_id     varchar(64) NOT NULL,
    password_hash           varchar(512) NOT NULL,
    status                  smallint    NOT NULL,
    mfa_enrollment_state    smallint    NOT NULL,
    registered_at           timestamptz NOT NULL,
    deactivated_at          timestamptz NULL,
    crypto_shredded_at      timestamptz NULL,
    CONSTRAINT pk_users PRIMARY KEY (id),
    CONSTRAINT ck_users_status CHECK (status IN (1, 2)),
    CONSTRAINT ck_users_mfa_state CHECK (mfa_enrollment_state IN (0, 1, 2))
);

CREATE TABLE IF NOT EXISTS cmp_identity.user_mfa_factors
(
    id                uuid        NOT NULL,
    user_id           uuid        NOT NULL,
    type              smallint    NOT NULL,
    secret_ciphertext bytea       NOT NULL,
    status            smallint    NOT NULL,
    enrolled_at       timestamptz NOT NULL,
    revoked_at        timestamptz NULL,
    CONSTRAINT pk_user_mfa_factors PRIMARY KEY (id),
    CONSTRAINT ck_user_mfa_factors_type CHECK (type IN (1, 2, 3))
);

CREATE TABLE IF NOT EXISTS cmp_identity.user_sessions
(
    id         uuid        NOT NULL,
    user_id    uuid        NOT NULL,
    opened_at  timestamptz NOT NULL,
    revoked_at timestamptz NULL,
    CONSTRAINT pk_user_sessions PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS cmp_identity.refresh_tokens
(
    id         uuid         NOT NULL,
    session_id uuid         NOT NULL,
    user_id    uuid         NOT NULL,
    token_hash bytea        NOT NULL,
    expires_at timestamptz  NOT NULL,
    rotated_at timestamptz  NULL,
    revoked_at timestamptz  NULL,
    CONSTRAINT pk_refresh_tokens PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS cmp_identity.password_recovery_tokens
(
    id         uuid         NOT NULL,
    user_id    uuid         NOT NULL,
    token_hash bytea        NOT NULL,
    expires_at timestamptz  NOT NULL,
    used_at    timestamptz  NULL,
    CONSTRAINT pk_password_recovery_tokens PRIMARY KEY (id)
);

-- ============================================================
-- 2. Tablas multi-tenant (RLS, Doc 02 §3.2)
-- ============================================================
CREATE TABLE IF NOT EXISTS cmp_identity.company_memberships
(
    id           uuid        NOT NULL,
    user_id      uuid        NOT NULL,
    company_id   uuid        NOT NULL,
    status       smallint    NOT NULL,
    created_at   timestamptz NOT NULL,
    suspended_at timestamptz NULL,
    revoked_at   timestamptz NULL,
    CONSTRAINT pk_company_memberships PRIMARY KEY (id),
    CONSTRAINT ck_company_memberships_status CHECK (status IN (1, 2, 3))
);

CREATE TABLE IF NOT EXISTS cmp_identity.invitations
(
    id                   uuid         NOT NULL,
    company_id           uuid         NOT NULL,
    email_hash           bytea        NOT NULL,
    email_ciphertext     bytea        NULL,
    email_key_id         varchar(64)  NOT NULL,
    token_hash           bytea        NOT NULL,
    status               smallint     NOT NULL,
    created_at           timestamptz  NOT NULL,
    expires_at           timestamptz  NOT NULL,
    resolved_at          timestamptz  NULL,
    accepted_by_user_id  uuid         NULL,
    CONSTRAINT pk_invitations PRIMARY KEY (id),
    CONSTRAINT ck_invitations_status CHECK (status IN (1, 2, 3, 4))
);

-- ============================================================
-- 3. Índices
-- ============================================================
CREATE UNIQUE INDEX IF NOT EXISTS ux_users_email_hash
    ON cmp_identity.users (email_hash);
CREATE INDEX IF NOT EXISTS ix_user_mfa_factors_user_id
    ON cmp_identity.user_mfa_factors (user_id);
CREATE INDEX IF NOT EXISTS ix_user_sessions_user_id
    ON cmp_identity.user_sessions (user_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_refresh_tokens_token_hash
    ON cmp_identity.refresh_tokens (token_hash);
CREATE INDEX IF NOT EXISTS ix_refresh_tokens_session_id
    ON cmp_identity.refresh_tokens (session_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_password_recovery_token_hash
    ON cmp_identity.password_recovery_tokens (token_hash);
CREATE INDEX IF NOT EXISTS ix_company_memberships_company_id
    ON cmp_identity.company_memberships (company_id);
CREATE INDEX IF NOT EXISTS ix_company_memberships_user_id
    ON cmp_identity.company_memberships (user_id);

-- Una sola invitación Pending por empresa y email (Doc 04 §5.1, prueba U8).
CREATE UNIQUE INDEX IF NOT EXISTS ux_invitations_pending
    ON cmp_identity.invitations (company_id, email_hash)
    WHERE status = 1;
CREATE UNIQUE INDEX IF NOT EXISTS ux_invitations_token_hash
    ON cmp_identity.invitations (token_hash);

-- ============================================================
-- 4. Row-Level Security (solo tablas multi-tenant, Doc 01 §5.6)
-- ============================================================
ALTER TABLE cmp_identity.company_memberships ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_identity.company_memberships FORCE ROW LEVEL SECURITY;
CREATE POLICY company_memberships_tenant_isolation ON cmp_identity.company_memberships
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

ALTER TABLE cmp_identity.invitations ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_identity.invitations FORCE ROW LEVEL SECURITY;
CREATE POLICY invitations_tenant_isolation ON cmp_identity.invitations
    USING (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    )
    WITH CHECK (
        company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
        OR current_setting('app.bypass_rls', true) = 'on'
    );

-- ============================================================
-- 5. Permisos de mínimo privilegio (Doc 01 §5.6)
-- ============================================================
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.users TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.user_mfa_factors TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.user_sessions TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.refresh_tokens TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.company_memberships TO cmp_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.invitations TO cmp_app;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.users TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.user_mfa_factors TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.user_sessions TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.refresh_tokens TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.company_memberships TO cmp_worker;
        GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_identity.invitations TO cmp_worker;
    END IF;
END $$;
