# CMP — Eventos y Sincronización

**Especificación de Arquitectura N.º 10**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–09 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 10 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Sobre común de eventos (`envelope.v1.json`) y catálogo canónico (Secciones 11.4 y 25.4)
3. Contratos de payload (JSON Schema v1) de los eventos núcleo
4. Motor Transactional Outbox y `CMP Worker` (Sección 11.5)
5. Seguridad de webhooks, política de reintentos, ACK y Dead Letter (Secciones 11.5, 11.6 y 25.4)
6. Estrategia de caché local cifrada y recuperación ante indisponibilidad en productos satélite (Secciones 11.7 y 11.8)
7. Contrato público `IEventsApi`, endpoints REST y matriz de pruebas
8. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **Events** (`Cmp.Modules.Events`) y los protocolos de sincronización y resiliencia entre CMP y los productos satélite, conforme a las Secciones 11.4, 11.5, 11.6, 11.7, 11.8 y 25.4 de la constitución v0.2.1 y a los Documentos 01–09 (Aprobados). Cubre:

- El sobre común de eventos (`envelope.v1.json`) y el catálogo canónico de eventos núcleo con sus contratos JSON Schema v1, garantizando **cero PII directa** (Sección 14).
- El motor **Transactional Outbox** en PostgreSQL y el algoritmo de consumo concurrente del `CMP Worker` con `SELECT ... FOR UPDATE SKIP LOCKED`.
- La abstracción `IEventPublisher` / `IEventBus`, diseñada para migrar el transporte interno a **RabbitMQ** en el futuro sin alterar contratos ni módulos de dominio (Sección 11.5).
- La seguridad de webhooks salientes: firma **HMAC-SHA256**, cabeceras, validación anti-replay (±5 minutos) e idempotencia por `eventId` (Sección 11.6).
- Los canales diferenciados de entrega: canal estándar y canal **Push Revocation** (`HighPriorityRevocation`, timeout de 5 s, ejecución inmediata) (Sección 11.8).
- La política de reintentos con backoff exponencial y jitter, la clasificación de errores transitorios vs. permanentes, las condiciones de ACK (HTTP 2xx dentro de 10 s), la Dead Letter, el panel de monitoreo y el reprocesamiento manual (Secciones 11.5 y 19.4).
- La guía normativa de sincronización para productos satélite: caché local cifrada (AES-256-GCM), tolerancia de 72 h del `SignedLicenseLease` y protocolo de reconexión tras indisponibilidad de CMP (Secciones 11.7 y 11.8).
- El contrato público `IEventsApi`, los endpoints REST del módulo y la matriz completa de pruebas unitarias e integración.

Este documento **no** define: el modelo de datos físico (Doc 02, Aprobado), las credenciales M2M y el `Sync Digest` (Doc 09, Aprobado), el modelo exacto del `SignedLicenseLease` (Doc 07, Sección 5) ni la infraestructura de los productos satélite (que reciben aquí una **guía normativa**, no una especificación de implementación).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Modelo híbrido: REST para operaciones inmediatas, webhooks HTTP para notificaciones, consultas periódicas para recuperación | 11.4 |
| R2 | Estructura común de eventos: `eventId`, `eventType`, `occurredAt`, `companyId`, `productId`, `schemaVersion`, `correlationId`, `payload`; documentados con JSON Schema | 11.4 |
| R3 | Transactional Outbox en PostgreSQL; Worker independiente; reintentos, ACK, Dead Letter, idempotencia, registro de fallos y reprocesamiento manual; evolución futura a RabbitMQ sin cambiar contratos | 11.5 |
| R4 | Firma HMAC-SHA256 de webhooks con timestamp, eventId, keyId y schemaVersion; secretos independientes por producto y endpoint | 11.6 |
| R5 | Cachés locales cifradas con claves protegidas fuera de los datos; Signed License Leases de 72 h | 11.7, 11.8 |
| R6 | Push Revocation de alta prioridad para revocaciones críticas; Sync Digest para detección de drift | 11.8 |
| R7 | No se reintentan indefinidamente errores permanentes (Sección 19.4); registro de intentos, panel de seguimiento y reprocesamiento manual | 19.4 |
| R8 | Persistencia estricta en UTC (`timestamptz`); UUID v7 generados por aplicación | 23.5, 24.1 |
| R9 | Sin PII directa en eventos (las personas se referencian por `UserId` UUID v7) | 14 |

---

## 2. Sobre común de eventos (`envelope.v1.json`) y catálogo canónico (Secciones 11.4 y 25.4)

### 2.1. Ubicación y gobernanza de los contratos

Los contratos de eventos son **artefactos versionados del monorepo** (Doc 01, Sección 6.1), escritos a mano y validados en CI:

```text
contracts/events/
├── v1/
│   ├── envelope.v1.json              # Sobre común (fuente de verdad, Sección 11.4)
│   ├── UserDeactivated.v1.json
│   ├── UserRoleChanged.v1.json
│   ├── MembershipSuspended.v1.json
│   ├── SessionRevoked.v1.json
│   ├── LicenseActivated.v1.json
│   ├── LicenseSuspended.v1.json
│   ├── SubscriptionRenewed.v1.json
│   ├── CompanySuspended.v1.json
│   ├── CompanyReactivated.v1.json
│   ├── CompanyDeactivated.v1.json
│   └── ProductModuleChanged.v1.json
└── rules/                            # Reglas de compatibilidad (Spectral + verificación de breaking changes)
```

Reglas de gobernanza (Secciones 11.4, 21.4 y 24.2):

1. **Contrato primero:** un cambio de evento comienza editando el JSON Schema en `/contracts`; la implementación se ajusta al contrato (Specification-Driven Development, Sección 21.4).
2. **Validación en CI:** `scripts/validate-contracts.sh` valida cada evento contra `envelope.v1.json` y verifica compatibilidad hacia atrás; un cambio incompatible sin nueva `schemaVersion` **bloquea el merge**.
3. **Conformidad bidireccional:** `Cmp.ContractTests` verifica que todo evento emitido por el código valida contra su JSON Schema publicado.
4. **Compatibilidad dentro de una versión:** solo cambios aditivos (propiedades opcionales nuevas). Prohibido: renombrar/eliminar campos, hacer obligatorio un campo opcional, cambiar tipos o semántica. Un cambio incompatible exige `schemaVersion` nuevo (`v2`) y convivencia de versiones durante la transición (Sección 24.2).
5. **Retiro de versiones:** una `schemaVersion` antigua se retira cuando ningún producto activo la consuma, con aviso previo de al menos 90 días (regla provisional alineada con Doc 09, Sección 6.2, hasta definición final de la Sección 25.4).

### 2.2. Sobre común `envelope.v1.json`

Todo evento de integración de CMP se transporta en el sobre común definido por la Sección 11.4. El sobre es la **única estructura estable** del sistema de eventos: los payloads evolucionan por evento, el sobre evoluciona por versión de esquema.

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/envelope.v1.json",
  "title": "CMP Event Envelope v1",
  "type": "object",
  "additionalProperties": false,
  "required": [
    "eventId", "eventType", "occurredAt", "companyId", "productId",
    "schemaVersion", "correlationId", "priority", "payload"
  ],
  "properties": {
    "eventId": {
      "type": "string",
      "format": "uuid",
      "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$",
      "description": "Identificador único del evento, UUID v7 generado por la aplicación (Sección 24.1). Clave de idempotencia del consumidor: conocerlo no otorga autorización."
    },
    "eventType": {
      "type": "string",
      "enum": [
        "UserDeactivated", "UserRoleChanged", "MembershipSuspended",
        "SessionRevoked", "LicenseActivated", "LicenseSuspended",
        "SubscriptionRenewed", "CompanySuspended", "CompanyReactivated",
        "CompanyDeactivated", "ProductModuleChanged"
      ],
      "description": "Tipo canónico del evento. Cada tipo tiene su JSON Schema versionado en contracts/events/v1/."
    },
    "occurredAt": {
      "type": "string",
      "format": "date-time",
      "description": "Momento del hecho de negocio en UTC ISO 8601 (Sección 23.5). Persistido como timestamptz; nunca ajustado por reintentos."
    },
    "companyId": {
      "type": ["string", "null"],
      "format": "uuid",
      "description": "Empresa afectada (UUID v7). Nulo solo para eventos globales de catálogo (p. ej. ProductModuleChanged de catálogo)."
    },
    "productId": {
      "type": ["string", "null"],
      "format": "uuid",
      "description": "Producto al que se dirige o que origina el evento (UUID v7). Nulo para eventos de plataforma."
    },
    "schemaVersion": {
      "type": "string",
      "const": "1",
      "description": "Versión del contrato del evento (Sección 11.4). Los cambios incompatibles exigen nueva versión (Sección 24.2)."
    },
    "correlationId": {
      "type": ["string", "null"],
      "format": "uuid",
      "description": "Identificador de correlación de la operación origen; se propaga en logs, auditoría y respuestas HTTP (Doc 09, Sección 6.3)."
    },
    "priority": {
      "type": "string",
      "enum": ["Normal", "HighPriorityRevocation"],
      "description": "Canal de entrega. Normal: outbox con backoff. HighPriorityRevocation: Push Revocation inmediato (Sección 11.8)."
    },
    "payload": {
      "type": "object",
      "description": "Carga útil específica del eventType; valida contra <eventType>.v1.json."
    }
  }
}
```

Reglas del sobre:

1. **`eventId` es UUID v7** generado por la aplicación (Sección 24.1): ordenable por tiempo, no reutilizado, y clave de idempotencia universal del consumidor.
2. **`occurredAt` es UTC ISO 8601** (Sección 23.5): se fija en el momento del hecho de negocio, dentro de la transacción que lo produce, y **no se modifica** en reintentos ni reprocesamientos.
3. **`priority`** determina el canal de entrega (Sección 5.4): `Normal` viaja por el outbox con backoff; `HighPriorityRevocation` se entrega por el canal Push Revocation con timeout de 5 s y ejecución inmediata.
4. **`companyId` y `productId`** permiten al consumidor enrutar y aislar: un producto solo recibe eventos de las empresas dentro de su alcance (Doc 09, Sección 5.2).
5. **Sin PII directa** (Sección 14): ni el sobre ni ningún payload contienen nombres, correos, teléfonos ni datos personales en claro; las personas se referencian por `UserId` (UUID v7).

### 2.2.1. Regla transversal anti-PII (Sección 14)

Ningún payload del catálogo contiene PII directa (nombres, correos, teléfonos). Las personas se referencian **exclusivamente** por `UserId` (UUID v7) y las empresas por `CompanyId`. Esta regla es verificada por las pruebas de contrato (Sección 7.4): todo campo de payload debe ser un identificador técnico, un estado de enumeración o un timestamp; la presencia de un campo de texto libre con datos personales es un defecto bloqueante. El descifrado de PII ocurre únicamente en memoria dentro de CMP (Doc 04, Sección 2.2); los eventos nunca transportan PII ni material cifrado de identidad.

### 2.3. Catálogo canónico de eventos núcleo

| eventType | Módulo emisor | Disparador | priority | Consumidores típicos |
|---|---|---|---|---|
| `UserDeactivated` | Identity | Desactivación de `GlobalUser` (Doc 04, Sección 2.1) | `HighPriorityRevocation` | Productos (corte de acceso), Audit |
| `UserRoleChanged` | Authorization | Cambio de rol, override o revocación (Doc 05, Sección 4.3) | `Normal` | Productos (permisos locales), Audit |
| `MembershipSuspended` | Identity | Suspensión de `CompanyMembership` | `HighPriorityRevocation` | Productos, Audit |
| `SessionRevoked` | Identity | Logout, robo de token, desactivación, revocación administrativa (Doc 04, Sección 3.3) | `HighPriorityRevocation` | Productos (Push Revocation), Audit |
| `LicenseActivated` | Licenses | Activación por pago confirmado (Doc 07, paso 4) | `Normal` | Productos, Notifications, Audit |
| `LicenseSuspended` | Licenses | Mora, retiro comercial, hueco de cobertura (Docs 07 y 08) | `HighPriorityRevocation` | Productos (Push Revocation), Notifications, Audit |
| `SubscriptionRenewed` | Subscriptions | Renovación pagada (nuevo período) | `Normal` | BillingDocuments, Notifications, Audit |
| `CompanySuspended` | Companies | Suspensión por mora (2+ facturas vencidas, Sección 10.2) | `HighPriorityRevocation` | Productos, Licenses, Notifications, Audit |
| `CompanyReactivated` | Companies | Regularización de deuda (Sección 10.3) | `Normal` | Productos, Licenses, Notifications |
| `CompanyDeactivated` | Companies | Baja lógica administrativa (Sección 10.4) | `HighPriorityRevocation` | Productos, Identity (revocar sesiones), Licenses |
| `ProductModuleChanged` | Products/Modules | Transición de catálogo (Doc 06, Sección 3.3) | `Normal` | Subscriptions, Licenses, Integrations, Productos |

Reglas del catálogo:

1. **Fuente única:** cada evento tiene exactamente un módulo emisor (Doc 01, Sección 4.2); los consumidores se suscriben sin acoplarse al emisor.
2. **Persistencia:** todo evento se persiste en `cmp_events.outbox_messages` dentro de la transacción de negocio (Sección 11.5) y se distribuye como webhook HMAC a los endpoints activos del producto (Sección 11.6).
3. **Extensibilidad:** agregar un `eventType` nuevo es un cambio compatible (aditivo); alterar la semántica de uno existente exige `schemaVersion` nuevo.
4. **Eventos internos vs. de integración:** los Integration Events en memoria entre módulos (Doc 01, Sección 4.2) comparten los mismos contratos; la distribución externa a productos satélite es responsabilidad exclusiva del módulo Events vía webhooks.

---

## 3. Contratos de payload (JSON Schema v1) de los eventos núcleo

Cada evento valida su `payload` contra el esquema correspondiente. Todos los esquemas comparten las convenciones: identificadores UUID v7, timestamps UTC ISO 8601, `additionalProperties: false` y **cero PII directa** (Sección 2.2.1). Los motivos (`reason`) son texto libre controlado por CMP; nunca contienen datos personales.

### 3.1. `UserDeactivated.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/UserDeactivated.v1.json",
  "title": "UserDeactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["userId", "deactivatedAt", "reason"],
  "properties": {
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 del Principal de Identidad Global (sin PII, Sección 14)." },
    "deactivatedAt": { "type": "string", "format": "date-time", "description": "UTC ISO 8601." },
    "reason": { "type": "string", "description": "Motivo administrativo registrado (sin PII)." }
  }
}
```

### 3.2. `UserRoleChanged.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/UserRoleChanged.v1.json",
  "title": "UserRoleChanged payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "userId", "membershipId", "changeType", "occurredAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "membershipId": { "type": "string", "format": "uuid" },
    "changeType": {
      "type": "string",
      "enum": ["RoleAssigned", "RoleRemoved", "OverrideAdded", "OverrideRevoked", "RolePermissionsChanged"],
      "description": "Doc 05, Sección 4.3."
    },
    "permissionKey": { "type": "string", "description": "Presente en cambios de override: <product_code>.<module_code>.<action>." },
    "effect": { "type": "string", "enum": ["Allow", "Deny"], "description": "Presente en OverrideAdded/OverrideRevoked." },
    "occurredAt": { "type": "string", "format": "date-time" }
  }
}
```

### 3.3. `MembershipSuspended.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/MembershipSuspended.v1.json",
  "title": "MembershipSuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "userId", "membershipId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "membershipId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string" }
  }
}
```

### 3.4. `SessionRevoked.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/SessionRevoked.v1.json",
  "title": "SessionRevoked payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["userId", "sessionId", "revokedAt", "reason"],
  "properties": {
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "sessionId": { "type": "string", "format": "uuid", "description": "Sesión base global revocada (Doc 04, Sección 6.3)." },
    "revokedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["Logout", "TokenTheftDetected", "UserDeactivated", "AdministrativeRevocation", "PasswordChanged"] }
  }
}
```

### 3.5. `LicenseActivated.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/LicenseActivated.v1.json",
  "title": "LicenseActivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "licenseId", "moduleId", "subscriptionId", "coverageStartAt", "coverageEndAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "licenseId": { "type": "string", "format": "uuid" },
    "subscriptionId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "coverageStartAt": { "type": "string", "format": "date-time" },
    "coverageEndAt": { "type": "string", "format": "date-time" }
  }
}
```

### 3.6. `LicenseSuspended.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/LicenseSuspended.v1.json",
  "title": "LicenseSuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "licenseId", "moduleId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "licenseId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["DelinquencyGraceExpired", "CompanySuspension", "InvoiceVoidedCoverageGap", "CommercialRetirement", "AdministrativeRevocation"] }
  }
}
```

### 3.7. `SubscriptionRenewed.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/SubscriptionRenewed.v1.json",
  "title": "SubscriptionRenewed payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "subscriptionId", "moduleId", "newCoverageStartAt", "newCoverageEndAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "subscriptionId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "newCoverageStartAt": { "type": "string", "format": "date-time" },
    "newCoverageEndAt": { "type": "string", "format": "date-time" },
    "invoiceId": { "type": ["string", "null"], "format": "uuid", "description": "Factura de renovación asociada (lógica, sin FK, Doc 02 R8)." }
  }
}
```

### 3.8. `CompanySuspended.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanySuspended.v1.json",
  "title": "CompanySuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["DelinquencyThresholdExceeded", "AdministrativeSuspension"] },
    "overdueUnpaidInvoices": { "type": "integer", "minimum": 2, "description": "Cantidad de facturas vencidas e impagas al momento de la suspensión (Sección 10.2)." }
  }
}
```

### 3.9. `CompanyReactivated.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanyReactivated.v1.json",
  "title": "CompanyReactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "reactivatedAt", "cause"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "reactivatedAt": { "type": "string", "format": "date-time" },
    "cause": { "type": "string", "enum": ["DelinquencyRegularized", "AdministrativeReactivation"] }
  }
}
```

### 3.10. `CompanyDeactivated.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanyDeactivated.v1.json",
  "title": "CompanyDeactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "deactivatedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "deactivatedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "description": "Motivo administrativo (sin PII)." }
  }
}
```

### 3.11. `ProductModuleChanged.v1.json`

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/ProductModuleChanged.v1.json",
  "title": "ProductModuleChanged payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["entityType", "productId", "changeType", "occurredAt"],
  "properties": {
    "entityType": { "type": "string", "enum": ["Product", "Module"] },
    "productId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": ["string", "null"], "format": "uuid", "description": "Nulo cuando entityType = Product." },
    "changeType": { "type": "string", "enum": ["Registered", "Retired", "CapabilitiesChanged"] },
    "occurredAt": { "type": "string", "format": "date-time" }
  }
}
```

Reglas transversales de los payloads:

1. **`additionalProperties: false`** en todos los esquemas: un campo no declarado invalida el evento en CI y en el consumidor (fail-closed ante drift de contratos).
2. **Identificadores técnicos únicamente:** toda referencia a personas es `userId`/`membershipId` (UUID v7); toda referencia a entidades de negocio es `companyId`/`productId`/`moduleId`/`licenseId`/`subscriptionId`/`sessionId`.
3. **Enumeraciones cerradas:** los estados y motivos son enums cerrados; agregar un valor es cambio compatible documentado, alterar valores existentes es incompatible.
4. **Timestamps UTC ISO 8601** (Sección 23.5), generados en la transacción del hecho de negocio.

---

## 4. Motor Transactional Outbox y `CMP Worker` (Sección 11.5)

### 4.1. Flujo transaccional de escritura en `cmp_events.outbox_messages`

El Transactional Outbox (Sección 11.5) garantiza **atomicidad entre el estado de negocio y el evento**: no existe ventana en la que el hecho de negocio esté confirmado y el evento no exista, ni viceversa. El patrón de escritura es obligatorio para todo módulo emisor:

```csharp
// Cmp.BuildingBlocks.Infrastructure/IOutboxWriter.cs (puerto transversal, Doc 01, Sección 4.4)
public interface IOutboxWriter
{
    /// <summary>Encola un evento de integración en cmp_events.outbox_messages DENTRO de la
    /// transacción de negocio en curso. No abre transacción propia; si la transacción del
    /// comando hace rollback, el evento nunca existió (Sección 11.5).</summary>
    Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}

// Cmp.Modules.Events.PublicApi/IntegrationEventEnvelope.cs
public sealed record IntegrationEventEnvelope(
    Guid EventId,            // UUID v7 (app)
    string EventType,        // p. ej. "LicenseSuspended"
    DateTimeOffset OccurredAt,
    Guid? CompanyId,
    Guid? ProductId,
    string SchemaVersion,    // "1"
    Guid? CorrelationId,
    EventPriority Priority,  // Normal | HighPriorityRevocation
    JsonDocument Payload);   // valida contra <EventType>.v1.json
```

```mermaid
sequenceDiagram
    autonumber
    participant H as Handler de comando (p. ej. Licenses)
    participant TX as Transacción de negocio (EF Core)
    participant LIC as cmp_licenses.licenses
    participant OUT as cmp_events.outbox_messages
    participant PG as PostgreSQL

    H->>TX: Begin transaction (RLS: app.current_company_id fijado, Doc 01 Sección 5.4)
    H->>LIC: UPDATE licenses SET status='Suspended' (regla de negocio)
    H->>OUT: INSERT outbox_messages (envelope completo, status='Pending', priority)
    Note over OUT: Misma transacción: commit atómico de estado + evento
    TX-->>H: Commit
    Note over PG: Si el commit falla, ni el estado ni el evento existen (atomicidad)
    Note over PG: El evento es invisible al Worker hasta el commit (aislamiento READ COMMITTED)
```

Reglas del flujo transaccional:

1. **Misma transacción, mismo `DbContext`/conexión:** el `INSERT` en `outbox_messages` se ejecuta sobre la conexión y transacción abierta por el `DbContext` del módulo emisor (patrón del Doc 01, Sección 5.7). Nunca se usa una conexión o transacción separada: eso rompería la atomicidad.
2. **El evento se construye antes del `SaveChangesAsync`:** el agregado emite el evento de dominio; el handler lo traduce a `IntegrationEventEnvelope` y lo agrega al outbox; `SaveChangesAsync` persiste ambos en un solo commit.
3. **`occurred_at` se fija en la transacción** (UTC, Sección 23.5) y es inmutable: los reintentos no lo alteran.
4. **`priority` se decide en la emisión** según el catálogo (Sección 2.3): los eventos de revocación crítica nacen `HighPriorityRevocation` y el Worker los trata de inmediato (Sección 5.4).
5. **Sin doble emisión:** la idempotencia de comandos (Docs 03, 07 y 08) garantiza que re-aplicar un comando no inserta un segundo evento; la unicidad lógica la aporta el `eventId` (UUID v7) y las invariantes de idempotencia de cada agregado.
6. **RLS:** `outbox_messages` es tabla global (Doc 02, Sección 3.10, acceso del Worker); el `company_id` del sobre se persiste en la fila para que el Worker fije su contexto por unidad de trabajo (Doc 03, Sección 4.3).

### 4.2. Algoritmo de polling/consumo concurrente del `CMP Worker` (`FOR UPDATE SKIP LOCKED`)

El `CMP Worker` es un proceso .NET 10 Background Worker **stateless** (Doc 01, Sección 2.4) que consume el outbox con múltiples instancias horizontales sin duplicar entregas. El mecanismo de exclusión mutua cooperativa es `SELECT ... FOR UPDATE SKIP LOCKED` en PostgreSQL: cada instancia reclama lotes exclusivos y las instancias restantes saltan las filas ya bloqueadas.

```csharp
// Cmp.Modules.Events.Infrastructure/OutboxPoller.cs
public sealed class OutboxPoller(
    TenantDbConnectionFactory connectionFactory,
    IEventBus eventBus,
    TimeProvider clock,
    ILogger<OutboxPoller> logger)
{
    /// <summary>Ciclo de consumo del outbox (Sección 11.5). Ejecutado por cada instancia
    /// del CMP Worker en un bucle BackgroundService. Seguro para N instancias concurrentes:
    /// FOR UPDATE SKIP LOCKED garantiza que cada mensaje lo reclame exactamente un worker.</summary>
    public async Task PollAsync(CancellationToken ct)
    {
        await using var connection = await connectionFactory.OpenWorkerConnectionAsync(ct);

        // 1. Reclamar un lote: bloquea filas y salta las bloqueadas por otras instancias.
        //    El lote mezcla prioridades: HighPriorityRevocation se ordena primero
        //    (CASE explícito: el orden alfabético de 'Normal' > 'HighPriorityRevocation'
        //    haría incorrecto un ORDER BY priority DESC).
        await using var tx = await connection.BeginTransactionAsync(ct);

        var claimed = await connection.QueryAsync<OutboxRow>("""
            WITH claimed AS (
                SELECT id
                FROM cmp_events.outbox_messages
                WHERE status IN ('Pending', 'Failed')
                  AND next_attempt_at <= now()
                ORDER BY CASE WHEN priority = 'HighPriorityRevocation' THEN 0 ELSE 1 END ASC,
                         next_attempt_at ASC
                LIMIT @batchSize
                FOR UPDATE SKIP LOCKED
            )
            UPDATE cmp_events.outbox_messages o
            SET status = 'Processing',
                attempts = o.attempts + 1
            FROM claimed c
            WHERE o.id = c.id
            RETURNING o.id, o.event_type, o.schema_version, o.occurred_at,
                      o.company_id, o.correlation_id, o.priority, o.payload, o.attempts;
            """, new { batchSize = 50 }, tx);

        await tx.CommitAsync(ct);   // libera los locks; el procesamiento continúa fuera

        // 2. Procesar cada mensaje fuera de la transacción de claim (entrega HTTP larga).
        foreach (var message in claimed)
            await DispatchAsync(message, ct);
    }
}
```

Reglas del algoritmo de consumo:

1. **`FOR UPDATE SKIP LOCKED`** es el mecanismo de exclusión: dos instancias del Worker nunca procesan el mismo mensaje simultáneamente; la segunda lo salta sin bloquearse (cero contención, escalado horizontal lineal hasta el límite del índice `ix_outbox_pending`).
2. **Lotes pequeños con commit inmediato del claim:** el lock se libera al confirmar la transacción de claim (`status = 'Processing'`); la entrega HTTP (hasta 10 s) ocurre fuera, sin retener locks ni conexiones.
3. **Recuperación ante caída de un Worker:** si una instancia muere con mensajes en `Processing`, el job `OutboxRecoverySweeper` re-encola los mensajes `Processing` con `next_attempt_at` vencido hace más de un umbral de seguridad (p. ej. 2 minutos): el mensaje vuelve a `Pending` y se reintenta. La idempotencia del consumidor (Sección 5.3) hace inofensiva la posible doble entrega.
4. **Orden:** no se garantiza orden global entre eventos distintos (entrega at-least-once); el orden sí se respeta por par `(companyId, eventType)` dentro del lote. Los consumidores deben ser idempotentes y tolerar reordenamiento (Sección 5.3).
5. **Backpressure:** el tamaño de lote (por defecto 50) y el intervalo de polling (por defecto 1 s, con backoff adaptativo hasta 10 s en reposo) son configurables por entorno; el polling no compite con el camino crítico de la API (conexiones separadas, rol `cmp_worker`).
6. **Contexto multi-tenant:** al procesar cada mensaje, el Worker fija `app.current_company_id` desde el `company_id` del envelope (Doc 03, Sección 4.3) para cualquier efecto colateral que consulte tablas multi-tenant.

### 4.3. Abstracción `IEventPublisher` / `IEventBus` (migración futura a RabbitMQ)

La Sección 11.5 exige que la infraestructura pueda evolucionar a RabbitMQ **sin modificar los contratos de eventos ni los módulos de dominio**. La frontera se materializa en dos puertos de `Cmp.BuildingBlocks.EventContracts`, definidos en términos del sobre común (Sección 2.2) y no de ningún transporte:

```csharp
// Cmp.BuildingBlocks.EventContracts/IEventPublisher.cs
namespace Cmp.BuildingBlocks.EventContracts;

/// <summary>Puerto de publicación de eventos de integración. Los módulos de dominio y
/// aplicación dependen SOLO de esta abstracción (Sección 11.5): el transporte es un
/// detalle de infraestructura reemplazable (PostgreSQL Outbox hoy, RabbitMQ mañana).</summary>
public interface IEventPublisher
{
    /// <summary>Persiste el evento en el transporte transaccional actual (Outbox) dentro
    /// de la transacción de negocio en curso.</summary>
    Task PublishAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}

// Cmp.BuildingBlocks.EventContracts/IEventBus.cs
public interface IEventBus
{
    /// <summary>Suscribe un handler para eventos de un tipo (consumo interno entre módulos).</summary>
    IDisposable Subscribe<TEvent>(IEventHandler<TEvent> handler) where TEvent : IntegrationEventEnvelope;

    /// <summary>Publica un evento ya persistido hacia los consumidores internos
    /// (despacho en memoria tras SaveChanges, Doc 01, Sección 4.3).</summary>
    Task PublishToSubscribersAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default);
}
```

Implementaciones y frontera de migración:

| Componente | Implementación actual (v1) | Implementación futura (RabbitMQ) | Contrato que no cambia |
|---|---|---|---|
| Escritura | `OutboxEventPublisher`: `INSERT` en `cmp_events.outbox_messages` dentro de la transacción | `RabbitMqEventPublisher` (publisher-confirms) o puente Outbox→RabbitMQ | `IEventPublisher` |
| Consumo interno | `InMemoryEventBus` (despacho tras `SaveChangesAsync`) | `RabbitMqEventBus` (colas por suscripción) | `IEventBus`, `IEventHandler<T>` |
| Distribución externa | `WebhookDispatcher` (HTTP + HMAC, Sección 5) | Idéntica: los webhooks salientes no dependen del transporte interno | `IWebhookDispatcher` |
| Contratos de eventos | `contracts/events/v1/*.json` | Idénticos (Sección 11.5: "sin modificar los contratos de eventos") | JSON Schemas |

Reglas de la abstracción:

1. **El dominio y la aplicación nunca conocen el transporte:** los handlers emiten eventos vía `IOutboxWriter`/`IEventPublisher` (Doc 01, Sección 4.4); ninguna referencia a PostgreSQL, HTTP o AMQ existe por debajo de `Infrastructure`.
2. **El sobre común es el contrato de transporte:** `IntegrationEventEnvelope` se serializa igual en outbox, RabbitMQ o webhook; la migración de transporte no altera `eventId`, `eventType`, `schemaVersion` ni payloads.
3. **Semántica de entrega preservada:** la migración a RabbitMQ mantiene at-least-once + idempotencia por `eventId` + Dead Letter; el consumidor no distingue el origen.
4. **Verificación arquitectural:** las pruebas de arquitectura (Doc 01, Sección 4.5) impiden que `Cmp.Modules.*.Domain/Application` referencien cualquier tipo de transporte; solo `Cmp.Modules.Events.Infrastructure` y los hosts conocen la implementación concreta.

---

## 5. Seguridad de webhooks, política de reintentos, ACK y Dead Letter (Secciones 11.5, 11.6 y 25.4)

### 5.1. Firma criptográfica HMAC-SHA256 (Sección 11.6)

Todo webhook saliente de CMP se firma con **HMAC-SHA256**. El secreto de firma es **independiente por producto y por endpoint** (Sección 11.6), se custodia en el Secret Manager y en la base de datos solo existe su referencia (`hmac_secret_key_id`, Doc 02, Sección 3.7); nunca viaja en el webhook ni se almacena en claro.

**Construcción exacta de la cadena firmada** (los cuatro componentes de la Sección 11.6 — timestamp, eventId, keyId, schemaVersion — participan de la firma):

```text
signedPayload = timestamp + "." + eventId + "." + schemaVersion + "." + rawBody
signature     = HMAC-SHA256(hmac_secret, signedPayload)   -- codificada en hexadecimal (lowercase)
```

Donde:

- `timestamp`: epoch Unix en segundos (UTC) del momento del envío.
- `eventId`: el `eventId` del sobre (UUID v7, Sección 2.2).
- `schemaVersion`: la `schemaVersion` del sobre (p. ej. `1`).
- `rawBody`: el cuerpo HTTP **exacto y sin re-serializar** (los bytes crudos que CMP envía; el consumidor verifica contra los bytes recibidos, nunca contra un objeto re-serializado).

**Cabeceras HTTP obligatorias de todo webhook:**

| Cabecera | Contenido |
|---|---|
| `X-CMP-Signature` | `sha256=<hex>` — HMAC-SHA256 de `signedPayload` con el secreto del endpoint |
| `X-CMP-Timestamp` | Epoch Unix en segundos del envío (mismo valor incluido en la cadena firmada) |
| `X-CMP-Event-Id` | `eventId` del sobre (idempotencia del consumidor) |
| `X-CMP-Key-Id` | Identificador de la clave HMAC usada (`hmac_secret_key_id`); permite rotación de secretos sin downtime |
| `X-CMP-Schema-Version` | Versión del contrato del evento |
| `Content-Type` | `application/json; charset=utf-8` |

**Validación del consumidor (producto satélite) — algoritmo obligatorio:**

```csharp
// Guía normativa para el producto satélite (Secciones 11.6 y 11.7)
public static WebhookValidationResult Validate(
    string rawBody,                       // bytes EXACTOS recibidos (no re-serializados)
    IReadOnlyDictionary<string, string> headers,
    DateTimeOffset receivedAt,
    Func<string, byte[]> resolveSecretByKeyId)   // Secret Manager local del producto
{
    // 1. Resolver el secreto por KeyId (soporta rotación: dos claves activas durante la ventana).
    var secret = resolveSecretByKeyId(headers["X-CMP-Key-Id"]);

    // 2. Anti-replay: ventana máxima de ±5 minutos entre X-CMP-Timestamp y el reloj local.
    var timestamp = DateTimeOffset.FromUnixTimeSeconds(long.Parse(headers["X-CMP-Timestamp"]));
    if (Math.Abs((receivedAt - timestamp).TotalMinutes) > 5)
        return WebhookValidationResult.ReplayRejected;

    // 3. Recalcular el HMAC sobre la cadena firmada con el rawBody EXACTO recibido.
    var signed = $"{headers["X-CMP-Timestamp"]}.{headers["X-CMP-Event-Id"]}." +
                 $"{headers["X-CMP-Schema-Version"]}.{rawBody}";
    var expected = Hex(HMACSHA256(secret, signed));
    if (!FixedTimeEquals(expected, headers["X-CMP-Signature"]["sha256="]))
        return WebhookValidationResult.InvalidSignature;

    // 4. Idempotencia por eventId: si ya fue procesado, ACK 200 sin re-procesar.
    if (await processedEvents.ContainsAsync(headers["X-CMP-Event-Id"]))
        return WebhookValidationResult.DuplicateAck;

    return WebhookValidationResult.Valid;
}
```

Reglas de seguridad:

1. **Comparación en tiempo constante** (`CryptographicOperations.FixedTimeEquals`): evita timing attacks en la verificación de la firma.
2. **Anti-replay ±5 minutos:** un webhook con `X-CMP-Timestamp` fuera de la ventana ±5 min se rechaza (`400`) sin procesar; el atacante no puede reenviar capturas antiguas. El consumidor debe usar un reloj razonablemente sincronizado (NTP).
3. **Idempotencia por `eventId`:** el consumidor registra los `eventId` procesados (al menos la ventana de reintentos, p. ej. 48 h) y responde `2xx` a duplicados sin re-aplicar efectos.
4. **Rotación de secretos HMAC:** cada endpoint de webhook tiene su secreto (`webhook_endpoints.hmac_secret_key_id`, Doc 02, Sección 3.7); la rotación publica la clave nueva y mantiene la anterior verificable durante una ventana de gracia (mismo patrón que la rotación M2M, Doc 09, Sección 3.3). El consumidor resuelve por `X-CMP-Key-Id`.
5. **Secretos independientes por producto y endpoint** (Sección 11.6): el compromiso de un endpoint no afecta a los demás; el secreto nunca se transmite ni se deriva del `ClientSecret` M2M.
6. **HTTPS estricto:** los endpoints de webhook deben ser HTTPS; CMP rechaza URLs `http://` al registrar `webhook_endpoints`.
7. **Sin PII en cabeceras ni logs:** la telemetría de entrega registra `eventId`, endpoint, código de respuesta y latencia; nunca el payload completo en logs (Sección 17.1).

### 5.2. Canales diferenciados: canal estándar vs. canal Push Revocation

La Sección 11.8 exige notificar revocaciones críticas "con la menor latencia posible, sin depender de la expiración natural de los tokens". El módulo Events opera **dos canales de entrega** con SLA distintos:

| Aspecto | Canal estándar (`Normal`) | Canal Push Revocation (`HighPriorityRevocation`) |
|---|---|---|
| Eventos | `UserRoleChanged`, `LicenseActivated`, `SubscriptionRenewed`, `CompanyReactivated`, `ProductModuleChanged` | `SessionRevoked`, `LicenseSuspended`, `CompanySuspended`, `UserDeactivated`, `MembershipSuspended`, `CompanyDeactivated` |
| Disparo | Polling del outbox (intervalo configurable, por defecto 1 s) | **Ejecución inmediata sin cola diferida**: el Worker despacha en cuanto reclama el mensaje, con prioridad de orden en el claim (Sección 4.2) |
| Timeout HTTP | 10 s (coincide con la ventana de ACK) | **5 s** (timeout corto: falla rápido y escala a reintento inmediato) |
| Reintentos | Backoff exponencial con jitter (Sección 5.5) | Primer reintento a los 2 s, luego la política estándar; el objetivo es latencia mínima de la primera entrega |
| Orden de polling | `next_attempt_at ASC` | Siempre primero en el `ORDER BY` del claim: `CASE WHEN priority = 'HighPriorityRevocation' THEN 0 ELSE 1 END ASC` (Sección 4.2) |
| Métricas | Latencia p50/p95/p99 de entrega | Latencia p99 de revocación (alerta si p99 > 30 s) |

Reglas del canal Push Revocation:

1. **Eventos cubiertos:** `SessionRevoked`, `LicenseSuspended`, `CompanySuspended`, `UserDeactivated` y `MembershipSuspended` (catálogo, Sección 2.3). Cualquier evento futuro de revocación crítica debe declararse `HighPriorityRevocation` en su emisión.
2. **Sin cola diferida:** el mensaje `HighPriorityRevocation` se ordena primero en el claim del poller y se despacha inmediatamente; no espera al siguiente ciclo de polling ni a mensajes `Normal` encolados antes.
3. **Timeout de 5 s:** si el producto no responde en 5 s, la entrega se marca fallida y entra al ciclo de reintentos; el producto también debe invalidar localmente al recibir el evento (no espera el ACK de CMP).
4. **Complemento del Sync Digest:** el Push Revocation minimiza la latencia de revocación; el Sync Digest (Doc 09, Sección 5) es la red de seguridad periódica que cubre drift silencioso (eventos perdidos, particiones, fallos de webhook).

### 5.2.1. Flujo de extremo a extremo

**Abanico (fan-out) multi-endpoint:** el `WebhookDispatcher` **no entrega a un único destino**: expande cada mensaje del Outbox hacia **todos los `webhook_endpoints` activos** del `productId` destino del sobre. Cuando el sobre tiene `productId` nulo (eventos de plataforma como `CompanySuspended`, `UserDeactivated` o `SessionRevoked`), la expansión alcanza a **todos los productos que tengan suscripciones o licencias activas** para la `companyId` del evento (alcance definido en Doc 09, Sección 5.2). Cada rama del abanico es **independiente**: se crea un registro de entrega y reintento propio por cada par `(outbox_message_id, webhook_endpoint_id)` en `webhook_deliveries`, con su propio estado, `next_attempt_at`, historial de intentos y transición a Dead Letter. El fallo de un endpoint nunca bloquea ni retrasa la entrega a los demás endpoints del mismo mensaje.

```mermaid
sequenceDiagram
    autonumber
    participant MOD as Módulo emisor (p. ej. Identity)
    participant OUT as cmp_events.outbox_messages
    participant WK as CMP Worker (OutboxPoller)
    participant HD as WebhookDispatcher
    participant P1 as Producto A (endpoint 1)
    participant P2 as Producto A (endpoint 2) / Producto B

    MOD->>OUT: INSERT envelope (priority=HighPriorityRevocation) [misma transacción]
    WK->>OUT: Claim FOR UPDATE SKIP LOCKED (prioridad alta primero)
    WK->>HD: Dispatch inmediato (sin cola diferida)
    HD->>HD: Fan-out: resuelve endpoints activos del productId<br/>(o productos con suscripciones activas si productId es nulo)
    loop Por cada (outbox_message_id, webhook_endpoint_id)
        HD->>HD: Firma HMAC-SHA256(timestamp.eventId.schemaVersion.rawBody)
        HD->>P1: POST webhook (X-CMP-Signature, X-CMP-Timestamp, X-CMP-Event-Id, X-CMP-Key-Id, X-CMP-Schema-Version)
        alt Respuesta 2xx dentro del timeout
            P1-->>HD: 200 (ACK)
            HD->>OUT: delivery 'Success', outbox 'Delivered' cuando todas las ramas confirman
        else Timeout / error transitorio
            HD->>OUT: delivery 'Failed', next_attempt_at = now + backoff(jitter) (rama independiente)
        else Error permanente (400/401/403/404/410)
            HD->>OUT: delivery 'Failed' → dead_letter_messages (rama independiente)
        end
    end
    P2-->>HD: Entrega paralela e independiente (mismo eventId, mismo HMAC con su propio secreto)
```

### 5.3. Política de reintentos, clasificación de errores y ACK

**Clasificación explícita de errores** (Secciones 11.5 y 19.4: "no se reintentarán indefinidamente errores permanentes"):

| Clase | Códigos / condiciones | Tratamiento |
|---|---|---|
| **Transitorios** | `408 Request Timeout`, `429 Too Many Requests`, `5xx` (500–599), timeout de conexión/lectura, error de DNS/TLS, conexión rechazada | Reintento con backoff exponencial + jitter hasta agotar la política (Sección 5.5); luego Dead Letter |
| **Permanentes** | `400 Bad Request`, `401 Unauthorized`, `403 Forbidden`, `404 Not Found`, `410 Gone` | **Directo a `dead_letter_messages` sin reintentar indefinidamente** (Sección 19.4): un 4xx de estos códigos indica un problema de contrato, credencial o configuración que ningún reintento corrige |
| **Éxito (ACK)** | HTTP `2xx` recibido **dentro de los 10 s** posteriores al envío | Entrega confirmada: `webhook_deliveries.status = 'Success'`, `outbox_messages.status = 'Delivered'` |

Reglas de ACK:

1. **ACK = HTTP 2xx dentro de 10 s** (canal estándar) o dentro de 5 s (canal Push Revocation). Cualquier otra respuesta — timeout, 3xx, 4xx, 5xx, cuerpo inválido — se trata según su clase (transitoria o permanente).
2. **El 2xx confirma la recepción, no el procesamiento:** el producto debe ACKear tras persistir el evento de forma durable (o tras verificar idempotencia), no antes de aplicarlo; si su procesamiento interno falla, el `eventId` queda registrado y el evento puede recuperarse por Sync Digest (Sección 6.4).
3. **Respuestas 3xx no siguen redirecciones** hacia hosts distintos del registrado: un redirect se trata como error permanente (protección anti-SSRF y de integridad del destino).

### 5.4. Política de reintentos con backoff exponencial y jitter

| Intento (tras el inicial) | Retardo base | Con jitter (±20 %) |
|---|---|---|
| 1 | 10 s | 8–12 s |
| 2 | 30 s | 24–36 s |
| 3 | 2 min | 96–144 s |
| 4 | 10 min | 8–12 min |
| 5 | 30 min | 24–36 min |
| 6 | 2 h | 96–144 min |

Reglas de reintentos:

1. **Backoff exponencial con jitter** (factor ×2,5 aprox., jitter uniforme ±20 % para evitar tormentas de reintentos sincronizadas): 10 s → 30 s → 2 m → 10 m → 30 m → 2 h. Tras el intento 6 agotado, el mensaje pasa a `dead_letter_messages` (Sección 5.5).
2. **`next_attempt_at`** se persiste en `outbox_messages`/`webhook_deliveries` (Doc 02, Sección 3.7): el reintento sobrevive reinicios del Worker y es visible en el panel de monitoreo.
3. **Cada intento se registra** en `webhook_deliveries` (attempt, status, response_status_code, last_error, delivered_at): el historial completo de intentos es auditable y consultable (Sección 19.4).
4. **Los eventos `HighPriorityRevocation`** usan la misma escala a partir del segundo reintento; su primer reintento ocurre a los 2 s para minimizar la ventana de exposición.
5. **Máximo 6 reintentos** (7 intentos totales): tras el último, el mensaje se marca `Failed` y se mueve a Dead Letter con su `failure_reason`. Nunca se reintenta indefinidamente (Sección 19.4).

### 5.5. Dead Letter, panel de monitoreo y reprocesamiento manual

La Dead Letter (Secciones 11.5 y 19.4) captura: (a) errores **permanentes** (400/401/403/404/410) en el primer intento, sin reintentar; (b) errores transitorios que agotan los 6 reintentos. La tabla canónica es `cmp_events.dead_letter_messages` (Doc 02, Sección 3.7).

```mermaid
flowchart TD
    A["Mensaje outbox<br/>Pending"] --> B{"Entrega HTTP"}
    B -->|"2xx ≤ 10 s"| C["Delivered / Success"]
    B -->|"408, 429, 5xx, timeout"| D["Failed + backoff<br/>10s→30s→2m→10m→30m→2h"]
    D -->|"agota 6 reintentos"| E["dead_letter_messages"]
    B -->|"400, 401, 403, 404, 410"| E
    E --> F["Panel de monitoreo<br/>(alerta a CMP Admin, Sección 15.1)"]
    F --> G{"Reprocesamiento manual"}
    G -->|"Reintentar"| H["Vuelve a Pending con intento nuevo"]
    G -->|"Descartar"| I["Marcado reprocessed_at + motivo (auditado)"]
    H --> C
```

Reglas de Dead Letter y operación:

1. **Panel de monitoreo:** el dashboard administrativo (Sección 15.2: "Distribución de eventos", "Estado del Worker") expone: mensajes pendientes por antigüedad, tasa de fallos por endpoint, Dead Letter abierta, latencia p95 de entrega y estado del Worker. Los **fallos de distribución de eventos** disparan notificación a CMP Admin (Sección 15.1).
2. **Reprocesamiento manual:** endpoint `POST /api/v1/events/dead-letter/{id}/reprocess` (Sección 7.2), exclusivo de CMP Admin, auditado; re-encola el mensaje original con un intento nuevo conservando el `eventId` (idempotencia intacta). El reprocesamiento masivo por `eventType` o rango temporal también está soportado.
3. **Descarte:** un mensaje de Dead Letter puede descartarse con motivo obligatorio; el descarte se audita (Sección 14) y la fila conserva `reprocessed_at` como marca de cierre (nunca se elimina físicamente).
4. **Alertas:** Dead Letter con crecimiento sostenido o mensajes con antigüedad > 24 h generan alerta operativa (Sección 19.3); los fallos de distribución de eventos son notificación transaccional a CMP Admin (Sección 15.1).
5. **Idempotencia del consumidor:** ante cualquier doble entrega (reintentos, recovery sweeper, reprocesamiento), el producto deduplica por `eventId` (Sección 5.1); CMP garantiza at-least-once, nunca exactly-once.

---

## 6. Estrategia de caché local cifrada y recuperación ante indisponibilidad en productos satélite (Secciones 11.7 y 11.8)

Esta sección es la **guía normativa** que todo producto satélite debe cumplir para operar ante indisponibilidad de CMP (Secciones 11.7 y 11.8). CMP no administra la infraestructura de los productos (Sección 24.4): la implementación concreta es responsabilidad de cada producto, pero el incumplimiento de estas reglas invalida la integración.

### 6.1. Contenido mínimo de la caché local cifrada

La Sección 11.7 obliga a los productos a conservar información local persistente sobre: identidad, permisos, licencias, módulos, estado de suscripción, expiración, última sincronización y versión de información. El conjunto mínimo de datos de la caché local:

| Dato | Fuente autoritativa | Uso local |
|---|---|---|
| Identidad y membresías | `cmp_identity` (vía tokens y eventos) | Validar usuarios y membresías sin consultar CMP |
| Permisos efectivos | Lease firmado (Doc 05, Sección 4.1) | Autorización local |
| Licencias y módulos | Lease (`active_modules`) + eventos `LicenseActivated`/`LicenseSuspended` | Enforce de acceso por módulo |
| Estado de suscripción y expiración | Lease + `SubscriptionRenewed` | Corte en `coverage_end_at` |
| `last_synced_at` y `state_digest` | Sync Digest (Doc 09, Sección 5) | Detección de drift |
| `eventId` procesados (ventana de idempotencia) | Webhooks | Deduplicación (Sección 5.1) |

### 6.2. Cifrado de la caché local (AES-256-GCM)

La Sección 11.8 exige: "las cachés locales estarán cifradas. Las claves se protegerán fuera de los datos cifrados."

| Aspecto | Regla normativa |
|---|---|
| Algoritmo | **AES-256-GCM** (AEAD: confidencialidad + integridad; un bit alterado invalida el descifrado) |
| Clave | 256 bits generados por CSPRNG, **una clave por producto** (opcionalmente por entorno), custodiada en el **Secret Manager / KMS del producto** |
| Ubicación de la clave | **Nunca junto a los datos cifrados** (Sección 11.8): no en el mismo disco, archivo, base de datos ni configuración adyacente a la caché. La clave vive en el KMS/Secret Manager del producto; la caché solo referencia su `key_id` |
| Nonce | 96 bits únicos por cifrado (contador o aleatorio criptográfico); nunca reutilizar un par (clave, nonce) |
| Rotación | La clave de caché se rota periódicamente; la clave anterior se conserva hasta re-cifrar la caché (mismo patrón de ventana que la rotación M2M, Doc 09, Sección 3.3) |
| Destrucción | Eliminar la clave en el KMS hace la caché irrecuperable (borrado criptográfico, mismo principio que el Crypto-Shredding de la Sección 14) |

Reglas complementarias:

1. **La caché nunca contiene PII en claro** (Sección 14): solo identificadores técnicos, estados y timestamps; el cifrado es una capa adicional, no un sustituto de la minimización.
2. **La caché no es autoritativa:** ante divergencia con CMP, prevalece el estado autoritativo de CMP al reconectar (Doc 05, Sección 4.2).
3. **Sin estado comercial en memoria volátil:** la caché debe ser persistente (disco cifrado o almacenamiento local cifrado), no solo memoria de proceso, para sobrevivir reinicios durante una interrupción de CMP.

### 6.3. Tolerancia de 72 horas del `SignedLicenseLease`

Durante una interrupción de CMP, el producto opera con el último `SignedLicenseLease` válido (Doc 07, Sección 5):

1. **Expiración real:** `min(lease.expires_at, license.coverage_end_at)` por módulo (Doc 07, Sección 5.2): el lease nunca extiende una licencia más allá de su período pagado.
2. **Renovación preventiva:** el producto renueva el lease cada 12–24 h en operación normal (Doc 07, Sección 5.3); una interrupción de CMP de hasta 72 h encuentra al producto con un lease vigente.
3. **Durante la interrupción:** el producto continúa con la última información válida respetando expiraciones; **no se permiten nuevas activaciones ni renovaciones** (Sección 11.7); los permisos temporales vencen localmente por su `expires_at` (Doc 05, Sección 4.1).
4. **Al vencer el lease sin CMP disponible:** el producto debe degradar el acceso según su política (típicamente modo solo-lectura o bloqueo), nunca extender la cobertura por su cuenta: el lease vencido no autoriza nada.

### 6.4. Protocolo de reconexión tras caída de CMP

```mermaid
sequenceDiagram
    autonumber
    participant P as Producto satélite
    participant API as CMP API
    participant CACHE as Caché local cifrada

    Note over P: CMP indisponible: opera con último lease válido (≤ 72 h)<br/>sin nuevas activaciones ni renovaciones (Sección 11.7)
    P->>API: 1. Detección de recuperación (health check / reintento con backoff)
    P->>API: 2. GET /sync-digest (If-None-Match: state_digest local)
    alt 304 Not Modified
        API-->>P: Sin drift: continúa con estado local
    else 200 + digest nuevo
        API-->>P: Divergencia detectada (drift)
        P->>API: 3. Descarga estado autoritativo (licencias, permisos, cupo)
        P->>API: 4. POST /api/v1/licenses/lease (renueva SignedLicenseLease, Doc 07)
        P->>CACHE: 5. Actualiza caché cifrada + state_digest + last_synced_at
        P->>P: 6. Re-aplica eventos pendientes si los hubo (idempotencia por eventId)
    end
    Note over P,CACHE: La reconciliación es idempotente; prevalece el estado autoritativo de CMP
```

Protocolo de reconexión (Sección 11.8: "la recuperación será automática"):

1. **Reconciliación vía Sync Digest:** al reconectar, el producto compara su `state_digest` local contra el digest autoritativo (Doc 09, Sección 5); solo ante divergencia descarga el estado completo.
2. **Descarga de estado autoritativo:** licencias, permisos efectivos, cupo y estado de empresa; la descarga es idempotente y reemplaza atómicamente la caché local (re-cifrada con la clave vigente).
3. **Renovación de leases:** tras la reconciliación, el producto renueva el `SignedLicenseLease` (Doc 07, Sección 5.3); no se permiten nuevas activaciones ni renovaciones durante la interrupción, solo al reconectar.
4. **Eventos pendientes:** los eventos emitidos durante la interrupción llegan por reintentos del outbox (hasta 2 h de backoff) o se recuperan por el digest; el producto deduplica por `eventId`.
5. **Prevalece CMP:** ante cualquier divergencia entre la caché local y el estado autoritativo, prevalece CMP (Doc 05, Sección 4.2); la caché local es una réplica firmada de tolerancia a fallos, nunca autoritativa.
6. **Frecuencia de sincronización periódica** (Sección 25.4): por defecto 15 min vía Sync Digest (Doc 09, Sección 5.4), configurable por producto; el Push Revocation cubre las revocaciones críticas entre ciclos.

---

## 7. Contrato público `IEventsApi`, endpoints REST y matriz de pruebas

### 7.1. Contrato público `IEventsApi`

```csharp
// Cmp.Modules.Events.PublicApi/IEventsApi.cs
namespace Cmp.Modules.Events.PublicApi;

/// <summary>Contrato público en memoria del módulo Events (Doc 01, Sección 4.2).
/// Consumido por los módulos emisores (vía IOutboxWriter/IEventPublisher), por el
/// dashboard (métricas de distribución) y por el pipeline de administración. Solo lectura
/// salvo la encolación, que es el puerto transversal IOutboxWriter (Doc 01, Sección 4.4).</summary>
public interface IEventsApi
{
    /// <summary>Estado de entrega de un evento por su eventId (soporte y monitoreo).</summary>
    Task<EventDeliveryStatusDto?> GetDeliveryStatusAsync(Guid eventId, CancellationToken ct = default);

    /// <summary>Métricas de distribución para el dashboard (Sección 15.2).</summary>
    Task<EventDistributionMetricsDto> GetDistributionMetricsAsync(CancellationToken ct = default);

    /// <summary>Dead Letter abierta (no reprocesada), para el panel de monitoreo.</summary>
    Task<IReadOnlyList<DeadLetterSummaryDto>> GetOpenDeadLettersAsync(CancellationToken ct = default);
}

public sealed record EventDeliveryStatusDto(
    Guid EventId, string EventType, string Status, int Attempts,
    DateTimeOffset OccurredAt, DateTimeOffset? DeliveredAt, string? LastError);

public sealed record DeadLetterSummaryDto(
    Guid Id, Guid OutboxMessageId, string EventType,
    string FailureReason, DateTimeOffset FailedAt, DateTimeOffset? ReprocessedAt);
```

Consumidores: `Dashboard` (Sección 15.2), `Notifications` (fallos de distribución, Sección 15.1) y `Audit`. El contrato es de **solo lectura**; la encolación de eventos viaja por `IOutboxWriter`/`IEventPublisher` y la operación por endpoints REST.

### 7.2. Endpoints REST

Expuestos mediante `MapEventsEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.Events.Infrastructure` (Doc 01, Sección 4.1). Los webhooks **salientes** no son endpoints de CMP: son entregas HTTP firmadas hacia los productos (Sección 5). Los endpoints `/api/v1/events/webhooks/*` agrupan la **administración** de los endpoints de webhook de cada producto.

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/events/webhooks/endpoints` | CMP Admin | `200` endpoints de webhook por producto | `403` |
| `POST` | `/api/v1/events/webhooks/endpoints` | CMP Admin Full | `201` + secreto HMAC (única visualización, Doc 09, Sección 3.1) | `400` (URL no HTTPS), `403`, `409` |
| `POST` | `/api/v1/events/webhooks/endpoints/{id}/rotate-secret` | CMP Admin Full | `201` nuevo secreto (única visualización) | `403`, `404` |
| `POST` | `/api/v1/events/webhooks/endpoints/{id}/deactivate` | CMP Admin Full | `200` | `403`, `404` |
| `GET` | `/api/v1/events/deliveries` | CMP Admin | `200` historial de entregas (filtros: eventId, endpoint, estado) | `403` |
| `GET` | `/api/v1/events/dead-letter` | CMP Admin | `200` Dead Letter abierta (paginada) | `403` |
| `POST` | `/api/v1/events/dead-letter/{id}/reprocess` | CMP Admin | `200` re-encolado | `403`, `404`, `409` (ya reprocesado) |
| `POST` | `/api/v1/events/dead-letter/reprocess-batch` | CMP Admin | `200` lote re-encolado (filtro por eventType/rango) | `403` |
| `DELETE` | `/api/v1/events/dead-letter/{id}` | CMP Admin (descarte con motivo) | `204` | `400` (sin motivo), `403`, `404` |

Notas:

- Ningún endpoint devuelve el secreto HMAC ni material derivado; la creación y rotación lo muestran **una sola vez** (mismo patrón que las credenciales M2M, Doc 09, Sección 3.1).
- El reprocesamiento y el descarte se auditan con actor, motivo y `eventId` (Sección 14).
- Los endpoints de administración no exponen payloads completos en listados; el payload se consulta por `eventId` con permiso específico y auditoría (Sección 17.1).

### 7.3. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Sobre común válido | Todo evento emitido valida contra `envelope.v1.json` (eventId UUID v7, occurredAt UTC, priority válida) |
| U2 | Payload valida contra su esquema | Cada evento emitido valida contra `<EventType>.v1.json`; campo extra → inválido (`additionalProperties: false`) |
| U3 | Cero PII en payloads | Ningún campo de payload contiene nombre/correo/teléfono; solo IDs técnicos, enums y timestamps (Sección 14) |
| U4 | Escritura transaccional del outbox | Rollback de la transacción de negocio ⇒ el evento no existe; commit ⇒ evento visible |
| U5 | `occurredAt` inmutable | Reintentos y reprocesamiento no alteran `occurred_at` |
| U6 | Claim concurrente | Dos pollers concurrentes con `FOR UPDATE SKIP LOCKED` reclaman lotes disjuntos; cero duplicados |
| U7 | Prioridad en el claim | `HighPriorityRevocation` se reclama antes que `Normal` con igual `next_attempt_at` |
| U8 | Recovery sweeper | Mensaje `Processing` huérfano (worker caído) vuelve a `Pending` tras el umbral |
| U9 | Firma HMAC determinista | Misma entrada (timestamp, eventId, schemaVersion, rawBody) y secreto → misma firma; byte distinto → firma distinta |
| U10 | Anti-replay | Timestamp con desviación > ±5 min → rechazo sin procesar |
| U11 | Clasificación de errores | 400/401/403/404/410 → Dead Letter inmediata; 408/429/5xx/timeout → reintento |
| U12 | Backoff con jitter | Secuencia 10s→30s→2m→10m→30m→2h con jitter ±20 %; `next_attempt_at` persistido |
| U13 | Agotamiento de reintentos | Tras 6 reintentos fallidos → `dead_letter_messages` con `failure_reason` |
| U14 | ACK por 2xx | 2xx dentro de 10 s marca `Delivered`; 2xx tardío (>10 s) se trata como timeout |
| U15 | Idempotencia de reprocesamiento | Reprocesar conserva el `eventId`; el consumidor deduplica |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Escritura atómica estado+evento | `UPDATE` de negocio + `INSERT` outbox en el mismo commit; rollback elimina ambos |
| I2 | Múltiples instancias del Worker | N instancias procesan N lotes disjuntos con `SKIP LOCKED`; ninguna entrega duplicada |
| I3 | Caída del Worker con mensajes `Processing` | El sweeper re-encola tras el umbral; entrega eventual; sin pérdida |
| I4 | Webhook firmado verificado por producto de prueba | Firma válida con las 5 cabeceras `X-CMP-*`; verificación en tiempo constante |
| I5 | Firma inválida | El consumidor rechaza (400) sin procesar; intento auditado |
| I6 | Replay fuera de ventana ±5 min | Rechazado sin procesar |
| I7 | Duplicado por reintento | El consumidor ACKea 2xx sin re-aplicar efectos (idempotencia por eventId) |
| I8 | Push Revocation: `SessionRevoked` | Entrega inmediata (sin cola diferida), timeout 5 s, prioridad en el claim |
| I9 | Push Revocation con producto caído | Reintento a 2 s y luego backoff; producto recupera por Sync Digest al reconectar |
| I10 | Error permanente 410 | Directo a Dead Letter en el primer intento, sin reintentos |
| I11 | Error transitorio 503 que se recupera | Reintentos con backoff; entrega exitosa antes de agotar |
| I12 | Agotamiento de reintentos | Dead Letter + alerta/notificación a CMP Admin (Sección 15.1) |
| I13 | Reprocesamiento manual | Mensaje re-encolado con mismo `eventId`; entrega exitosa; operación auditada |
| I14 | Panel: métricas de distribución | Pendientes, fallos por endpoint, Dead Letter y latencia visibles para CMP Admin |
| I15 | Rotación de secreto HMAC de endpoint | Durante la ventana ambas claves verifican (por `X-CMP-Key-Id`); sin entregas fallidas |
| I16 | Evento con payload inválido respecto a su JSON Schema | Rechazado en CI (`Cmp.ContractTests`); nunca se despacha |
| I17 | Evento de empresa A entregado solo a productos con alcance sobre A | Sin fugas a productos fuera de alcance (Doc 09, Sección 5.2) |
| I18 | Worker procesa evento con contexto RLS de la empresa del evento | Solo accede a filas de esa empresa (Doc 03, Sección 4.3) |
| I19 | Migración de transporte simulada | Cambiar `IEventPublisher`/`IEventBus` no altera contratos ni consumidores (prueba de arquitectura) |
| I20 | Reconexión tras indisponibilidad | Sync Digest detecta drift; producto resincroniza y renueva lease; idempotente |

**Criterios de aceptación generales:**

- Las pruebas de atomicidad del outbox (U4, I1), exclusión mutua del poller (U7, I2), firma y anti-replay (U9–U10, I4–I6), clasificación de errores (U11, I10) y Push Revocation (I8–I9) son **bloqueantes en CI/CD** (Sección 22.3).
- Ningún evento, log ni cabecera contiene PII directa (Sección 14); verificado en todas las pruebas de contrato.
- Toda entrega es at-least-once con idempotencia por `eventId`; ningún mensaje se pierde sin quedar en Dead Letter visible y reprocesable (Secciones 11.5 y 19.4).
- Ningún secreto HMAC aparece en logs, auditoría, eventos ni respuestas posteriores a su creación/rotación.

---

## 8. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 11.4 Modelo híbrido REST + webhooks + consultas periódicas | Secciones 1, 5.2, 6.4 |
| 11.4 Estructura común de eventos y JSON Schema | Secciones 2.2, 3 |
| 11.5 Transactional Outbox, Worker, reintentos, ACK, Dead Letter, idempotencia, registro de fallos, reprocesamiento manual | Secciones 4.1, 4.2, 5.3–5.5 |
| 11.5 Evolución a RabbitMQ sin cambiar contratos | Sección 4.3 |
| 11.6 Firma HMAC-SHA256 (timestamp, eventId, keyId, schemaVersion); secretos por producto y endpoint | Sección 5.1 |
| 11.7 Información local persistente; leases 72 h; tokens cortos | Secciones 6.1, 6.3 |
| 11.8 Push Revocation, Sync Digest, cachés cifradas con claves fuera de los datos | Secciones 5.2, 6.2–6.4 |
| 14 Sin PII directa en eventos | Secciones 2.2.1, 3 (reglas transversales) |
| 15.1/15.2 Notificaciones y dashboard de distribución de eventos | Sección 5.5 |
| 19.4 Reintentos, Dead Letter, panel, reprocesamiento, sin reintentos indefinidos | Secciones 5.3–5.5 |
| 19.3 Observabilidad (OTel, correlación) | Secciones 4.2, 5.1, 5.5 |
| 23.5 UTC estricto (`occurredAt`, `timestamptz`) | Secciones 2.2, 4.1 |
| 24.1 UUID v7 no reutilizados | Secciones 2.2, 5.1 |
| 24.2 Compatibilidad: múltiples versiones de eventos en transición | Sección 2.1 |
| 25.4 Contratos completos, reintentos, timeout, ACK, Dead Letter, frecuencia de sincronización, compatibilidad y retiro de versiones | Secciones 2.1, 5.3–5.5, 6.4 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación completa la especificación de la capa de integración (Documentos 09 y 10) y habilita el inicio del Punto 11 de la Sección 26 (Auditoría), desarrollado en el Documento 11.

---

**Fin de la Especificación de Arquitectura N.º 10 — CMP v0.2.1**
