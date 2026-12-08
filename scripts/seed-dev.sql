-- W0-T6: datos sintéticos deterministas para desarrollo local (Doc 17 §3.2).
-- UUID v7 FIJOS (nunca random): reproducibilidad entre desarrolladores.
-- Sin PII real: identificadores sintéticos, sin nombres/emails de personas reales.

-- ============================================================
-- 1. Empresas (cmp_companies)
-- ============================================================
INSERT INTO cmp_companies.companies (id, legal_name, tax_id, status, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000001', 'Empresa Demo Uno S.A.', 'DEMO-TAX-0001', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000002', 'Empresa Demo Dos S.R.L.', 'DEMO-TAX-0002', 'Active', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

-- ============================================================
-- 2. Usuarios de identidad (cmp_identity) — sin PII real
-- ============================================================
-- Nota: la PII real (nombre, email) vive cifrada con AES-256-GCM por usuario
-- (crypto-shredding, Doc 04 §5). El seed solo inserta los identificadores técnicos.
INSERT INTO cmp_identity.users (id, login_identifier, status, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000101', 'dev-admin', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000102', 'dev-user-a1', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000103', 'dev-user-b1', 'Active', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

-- Membresías (empresa + usuario)
INSERT INTO cmp_identity.memberships (id, company_id, user_id, status, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000201', '01900000-0000-7000-8000-000000000001', '01900000-0000-7000-8000-000000000101', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000202', '01900000-0000-7000-8000-000000000001', '01900000-0000-7000-8000-000000000102', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000203', '01900000-0000-7000-8000-000000000002', '01900000-0000-7000-8000-000000000103', 'Active', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

-- ============================================================
-- 3. Catálogo inicial de productos y módulos (cmp_products)
-- ============================================================
INSERT INTO cmp_products.products (id, code, name, status, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000301', 'cmp-core', 'CMP Core', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000302', 'cmp-suite-x', 'CMP Suite X', 'Active', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

INSERT INTO cmp_products.modules (id, product_id, code, name, status, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000311', '01900000-0000-7000-8000-000000000301', 'companies', 'Companies', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000312', '01900000-0000-7000-8000-000000000301', 'documents', 'Documents', 'Active', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000313', '01900000-0000-7000-8000-000000000302', 'licenses', 'Licenses', 'Active', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

-- ============================================================
-- 4. Suscripciones y licencias de demostración (cmp_licenses)
-- ============================================================
INSERT INTO cmp_licenses.subscriptions (id, company_id, module_id, status, coverage_start_at, coverage_end_at, created_at)
VALUES
  ('01900000-0000-7000-8000-000000000401', '01900000-0000-7000-8000-000000000001', '01900000-0000-7000-8000-000000000311', 'Active', '2026-01-01T00:00:00Z', '2027-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
  ('01900000-0000-7000-8000-000000000402', '01900000-0000-7000-8000-000000000002', '01900000-0000-7000-8000-000000000313', 'Active', '2026-01-01T00:00:00Z', '2027-01-01T00:00:00Z', '2026-01-01T00:00:00Z')
ON CONFLICT (id) DO NOTHING;

-- ============================================================
-- NOTA: las tablas referenciadas se crean con las migraciones de cada módulo
-- (Waves 1-3). Este seed es idempotente (ON CONFLICT DO NOTHING) y se ejecuta
-- solo si las tablas existen; en un monorepo recién inicializado, las migraciones
-- de W1+ lo habilitan progresivamente.
