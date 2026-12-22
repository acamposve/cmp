-- =============================================================================
-- W4-T4: Módulo Notifications (Doc 15 §5.1, §6.2)
-- Esquema cmp_notifications: solicitudes de notificación (historial + entrega
-- confiable con reintentos y Dead Letter propia) y preferencias operativas de
-- CMP Admin (exclusivamente operativas; las transaccionales son no desactivables).
-- Sin PII: destinatarios referenciados por UUID v7 (Doc 15 §5.1 regla 6).
-- =============================================================================

CREATE SCHEMA IF NOT EXISTS cmp_notifications;

-- ==== Solicitudes de notificación (historial + entrega, Doc 15 §5.1 regla 5) ==
CREATE TABLE IF NOT EXISTS cmp_notifications.notification_messages (
    id                uuid PRIMARY KEY,
    category          varchar(20)  NOT NULL CHECK (category IN ('Transactional', 'Operational')),
    notification_type varchar(60)  NOT NULL,
    channel           varchar(20)  NOT NULL CHECK (channel IN ('Email', 'Internal')),
    company_id        uuid         NULL,
    recipient_user_id uuid         NULL,
    subject           varchar(2000) NOT NULL,
    body              varchar(2000) NOT NULL,
    related_entity_id uuid         NULL,
    correlation_id    uuid         NULL,
    status            varchar(20)  NOT NULL DEFAULT 'Pending'
                      CHECK (status IN ('Pending', 'Sent', 'DeadLettered')),
    attempts          integer      NOT NULL DEFAULT 0,
    created_at        timestamptz  NOT NULL,
    delivered_at      timestamptz  NULL,
    row_version       bytea        NOT NULL DEFAULT ''::bytea,
    CONSTRAINT ck_notifications_delivered CHECK (
        (delivered_at IS NULL AND status <> 'Sent') OR (delivered_at IS NOT NULL AND status = 'Sent')
    )
);

CREATE INDEX IF NOT EXISTS ix_notifications_status ON cmp_notifications.notification_messages (status);
CREATE INDEX IF NOT EXISTS ix_notifications_category_time ON cmp_notifications.notification_messages (category, created_at);
CREATE INDEX IF NOT EXISTS ix_notifications_company ON cmp_notifications.notification_messages (company_id);

-- ==== Preferencias operativas de CMP Admin (Doc 15 §5.1 regla 2) =============
-- Una sola preferencia por admin+tipo+canal. SOLO tipos operativos: la
-- obligatoriedad de las transaccionales se refuerza en la capa de aplicación.
CREATE TABLE IF NOT EXISTS cmp_notifications.notification_preferences (
    id                uuid PRIMARY KEY,
    admin_user_id     uuid        NOT NULL,
    notification_type varchar(60) NOT NULL,
    channel           varchar(20) NOT NULL CHECK (channel IN ('Email', 'Internal')),
    enabled           boolean     NOT NULL,
    updated_at        timestamptz NOT NULL,
    row_version       bytea       NOT NULL DEFAULT ''::bytea,
    -- Solo tipos operativos configurables (Doc 15 §5.1 regla 2).
    CONSTRAINT ck_notification_preferences_operational CHECK (
        notification_type IN ('InvoiceOverdueSummary', 'DelinquencySummary', 'UserQuotaSummary',
                              'Renewals', 'ImportErrors', 'EventDeliveryFailures', 'SecurityAlerts')
    )
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_notification_preferences_admin_type_channel
    ON cmp_notifications.notification_preferences (admin_user_id, notification_type, channel);
