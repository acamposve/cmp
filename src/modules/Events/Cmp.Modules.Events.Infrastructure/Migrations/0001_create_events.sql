-- ============================================================
-- Migración 0001 — Módulo Events (Doc 10, Doc 02 §3.6)
-- Esquema cmp_events: outbox_messages, webhook_subscriptions,
-- webhook_deliveries. UTC estricto (timestamptz), UUID v7 por app.
-- ============================================================

CREATE SCHEMA IF NOT EXISTS cmp_events;

-- ------------------------------------------------------------
-- 1. outbox_messages (Doc 10 §4.1): tabla global (sin RLS por
-- empresa; el Worker fija contexto por unidad de trabajo).
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_events.outbox_messages (
    event_id        uuid        PRIMARY KEY,                -- UUID v7 (app)
    event_type      text        NOT NULL,
    occurred_at     timestamptz NOT NULL,                   -- UTC inmutable (Doc 10 §4.1 regla 3)
    company_id      uuid        NULL,
    product_id      uuid        NULL,
    schema_version  varchar(10) NOT NULL,
    correlation_id  uuid        NULL,
    priority        smallint    NOT NULL DEFAULT 0
                    CHECK (priority IN (0, 1)),             -- 0=Normal, 1=HighPriorityRevocation
    payload         jsonb       NOT NULL,
    status          smallint    NOT NULL DEFAULT 0
                    CHECK (status IN (0, 1, 2, 3)),         -- Pending|Processing|Dispatched|Failed
    created_at      timestamptz NOT NULL DEFAULT now(),
    dispatched_at   timestamptz NULL
);

-- Índice parcial del claim del Worker (Doc 10 §4.2): Pending ordenado
-- por prioridad (alta primero) y occurred_at ASC.
CREATE INDEX IF NOT EXISTS ix_outbox_pending
    ON cmp_events.outbox_messages (priority DESC, occurred_at ASC)
    WHERE status = 0;

-- ------------------------------------------------------------
-- 2. webhook_subscriptions (Doc 10 §5.1): endpoint HTTPS con
-- secreto HMAC independiente por producto y endpoint.
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_events.webhook_subscriptions (
    subscription_id             uuid        PRIMARY KEY,    -- UUID v7 (app)
    product_id                  uuid        NOT NULL,
    target_url                  text        NOT NULL
                                CHECK (target_url LIKE 'https://%'
                                       OR target_url LIKE 'http://127.0.0.1:%'
                                       OR target_url LIKE 'http://localhost:%'),  -- HTTPS estricto; loopback solo pruebas (Doc 10 §5.1 regla 6)
    event_types_filter          jsonb       NOT NULL DEFAULT '[]'::jsonb,
    signing_secret_key_id       text        NOT NULL,       -- referencia al Secret Manager (Doc 02 §3.7)
    rotated_secret_key_id       text        NULL,           -- ventana de gracia (Doc 10 §5.1 regla 4)
    rotated_secret_expires_at   timestamptz NULL,
    is_active                   boolean     NOT NULL DEFAULT true,
    created_at                  timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_webhook_subscriptions_product
    ON cmp_events.webhook_subscriptions (product_id)
    WHERE is_active = true;

-- ------------------------------------------------------------
-- 3. webhook_deliveries (Doc 10 §5.2.1): una rama del fan-out por
-- par (event_id, subscription_id); idempotencia exacta del fan-out.
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS cmp_events.webhook_deliveries (
    delivery_id     uuid        PRIMARY KEY,                -- UUID v7 (app)
    event_id        uuid        NOT NULL REFERENCES cmp_events.outbox_messages (event_id),
    subscription_id uuid        NOT NULL REFERENCES cmp_events.webhook_subscriptions (subscription_id),
    company_id      uuid        NULL,
    priority        smallint    NOT NULL DEFAULT 0
                    CHECK (priority IN (0, 1)),
    attempt_count   integer     NOT NULL DEFAULT 0,
    max_attempts    integer     NOT NULL DEFAULT 8
                    CHECK (max_attempts IN (8, 12)),        -- Normal=8, HighPriority=12
    next_attempt_at timestamptz NOT NULL,
    status          smallint    NOT NULL DEFAULT 0
                    CHECK (status IN (0, 1, 2, 3)),         -- Pending|InFlight|Delivered|DeadLettered
    last_http_status integer    NULL,
    last_error_code text        NULL,
    delivered_at    timestamptz NULL,
    created_at      timestamptz NOT NULL DEFAULT now()
);

-- Idempotencia exacta del fan-out: un par (evento, suscripción) = una entrega.
CREATE UNIQUE INDEX IF NOT EXISTS ux_webhook_deliveries_event_sub
    ON cmp_events.webhook_deliveries (event_id, subscription_id);

-- Índice parcial del entregador: entregas Pending vencidas.
CREATE INDEX IF NOT EXISTS ix_deliveries_due
    ON cmp_events.webhook_deliveries (next_attempt_at ASC)
    WHERE status = 0;

-- Índice de consulta de Dead Letter (Doc 10 §5.5).
CREATE INDEX IF NOT EXISTS ix_deliveries_dead_letter
    ON cmp_events.webhook_deliveries (created_at ASC)
    WHERE status = 3;

-- ------------------------------------------------------------
-- 4. Permisos (roles de la constitución §5.2): la app escribe el
-- outbox en su transacción; el Worker lee/actualiza; el migrador DDL.
-- Los GRANT son tolerantes a roles ausentes (entornos de prueba).
-- ------------------------------------------------------------
DO $$
DECLARE
    target_role text;
BEGIN
    FOREACH target_role IN ARRAY ARRAY['cmp_app', 'cmp_worker', 'cmp_migrator'] LOOP
        IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = target_role) THEN
            EXECUTE format('GRANT SELECT, INSERT, UPDATE ON cmp_events.outbox_messages TO %I', target_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_events.webhook_subscriptions TO %I', target_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE ON cmp_events.webhook_deliveries TO %I', target_role);
        END IF;
    END LOOP;
END $$;
