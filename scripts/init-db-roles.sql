-- W0-T6: roles PostgreSQL de mínimo privilegio (Doc 01 §5.6) y esquemas cmp_*.
-- Ejecutado automáticamente por el entrypoint del contenedor (docker-compose).
-- El superusuario del contenedor (cmp_admin) solo existe para bootstrap local.

-- ============================================================
-- 1. Roles de aplicación (mínimo privilegio, Doc 01 §5.6)
-- ============================================================

-- cmp_migrator: ejecuta migraciones (DDL). Único rol con CREATE en esquemas.
CREATE ROLE cmp_migrator LOGIN PASSWORD 'cmp_local_dev'
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;

-- cmp_app: API en línea. NOSUPERUSER NOBYPASSRLS: RLS le aplica SIEMPRE.
CREATE ROLE cmp_app LOGIN PASSWORD 'cmp_local_dev'
    NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION;

-- cmp_worker: procesa el Outbox y Push Revocation. Tampoco bypasea RLS.
CREATE ROLE cmp_worker LOGIN PASSWORD 'cmp_local_dev'
    NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION;

-- Historial de migraciones (fuera de los esquemas de dominio).
CREATE SCHEMA cmp_migrations AUTHORIZATION cmp_migrator;
DO $$
BEGIN
    EXECUTE format('GRANT CREATE ON DATABASE %I TO cmp_migrator', current_database());
END
$$;

-- ============================================================
-- 2. Esquemas de los 16 módulos + transversales (Doc 01 §5.5)
-- ============================================================
CREATE SCHEMA IF NOT EXISTS cmp_companies;
CREATE SCHEMA IF NOT EXISTS cmp_identity;
CREATE SCHEMA IF NOT EXISTS cmp_authorization;
CREATE SCHEMA IF NOT EXISTS cmp_products;
CREATE SCHEMA IF NOT EXISTS cmp_modules;
CREATE SCHEMA IF NOT EXISTS cmp_subscriptions;
CREATE SCHEMA IF NOT EXISTS cmp_billing;
CREATE SCHEMA IF NOT EXISTS cmp_licenses;
CREATE SCHEMA IF NOT EXISTS cmp_integrations;
CREATE SCHEMA IF NOT EXISTS cmp_events;
CREATE SCHEMA IF NOT EXISTS cmp_audit;
CREATE SCHEMA IF NOT EXISTS cmp_notifications;
CREATE SCHEMA IF NOT EXISTS cmp_privacy;
CREATE SCHEMA IF NOT EXISTS cmp_documents;
CREATE SCHEMA IF NOT EXISTS cmp_security;
CREATE SCHEMA IF NOT EXISTS cmp_administration;

-- Esquema transversal de outbox (Doc 10 §4.1)
CREATE SCHEMA IF NOT EXISTS cmp_events;

-- ============================================================
-- 3. Permisos de mínimo privilegio
-- ============================================================

-- cmp_migrator: DDL completo sobre los esquemas cmp_*.
GRANT USAGE, CREATE ON SCHEMA cmp_companies, cmp_identity, cmp_authorization,
  cmp_products, cmp_modules, cmp_subscriptions, cmp_billing, cmp_licenses,
  cmp_integrations, cmp_events, cmp_audit, cmp_notifications, cmp_privacy,
  cmp_documents, cmp_security, cmp_administration TO cmp_migrator;
ALTER DEFAULT PRIVILEGES FOR ROLE cmp_migrator IN SCHEMA cmp_companies, cmp_identity,
  cmp_authorization, cmp_products, cmp_modules, cmp_subscriptions, cmp_billing,
  cmp_licenses, cmp_integrations, cmp_events, cmp_audit, cmp_notifications,
  cmp_privacy, cmp_documents, cmp_security, cmp_administration
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cmp_app, cmp_worker;

-- cmp_app y cmp_worker: DML sobre tablas existentes (las crea cmp_migrator).
GRANT USAGE ON SCHEMA cmp_companies, cmp_identity, cmp_authorization,
  cmp_products, cmp_modules, cmp_subscriptions, cmp_billing, cmp_licenses,
  cmp_integrations, cmp_events, cmp_audit, cmp_notifications, cmp_privacy,
  cmp_documents, cmp_security, cmp_administration TO cmp_app, cmp_worker;
