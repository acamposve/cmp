# CMP — Suscripciones y Licencias

**Especificación de Arquitectura N.º 07**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–06 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 7 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio y máquinas de estados
3. Ciclo de vida de renovación mensual, período de gracia y cálculo de aniversarios
4. Flujo completo de solicitud de módulos adicionales (Sección 8.5)
5. Modelo exacto de *Signed License Lease* (72 h) y tolerancia offline
6. Contratos, Integration Events, endpoints REST y matriz de pruebas
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo de los dominios **Subscriptions** (`Cmp.Modules.Subscriptions`) y **Licenses** (`Cmp.Modules.Licenses`), conforme a las Secciones 8, 11.7 y 25.3 de la constitución v0.2.1 y a los Documentos 01–06 (Aprobados). Cubre:

- Modelo de dominio y máquinas de estados de suscripciones, licencias y solicitudes de módulos.
- Ciclo de vida de renovación mensual, período de gracia y cálculo de aniversarios.
- Flujo completo de solicitud de módulos adicionales (7 pasos).
- Modelo exacto del *Signed License Lease* (72 h) y tolerancia offline.
- Contratos públicos, Integration Events, endpoints REST y matriz de pruebas.

Este documento **no** define: la emisión y cobertura de facturas (Doc del módulo BillingDocuments), la firma de claves (Doc 04, Sección 4.2) ni la infraestructura de los productos satélite.

---

## 2. Modelo de dominio y máquinas de estados

### 2.1. Agregado `Subscription`

```csharp
// Cmp.Modules.Subscriptions.Domain/Subscription.cs
public sealed class Subscription : AggregateRoot
{
    public SubscriptionId Id { get; private set; }            // UUID v7
    public CompanyId CompanyId { get; private set; }          // lógica → cmp_companies (R8, Doc 02)
    public ModuleId ModuleId { get; private set; }            // lógica → cmp_modules (R8)
    public SubscriptionStatus Status { get; private set; }    // PendingPayment | Active | Expired | Cancelled
    public DateTimeOffset CoverageStartAt { get; private set; }   // timestamptz UTC
    public DateTimeOffset CoverageEndAt { get; private set; }     // timestamptz UTC
    public DateTimeOffset? GracePeriodEndsAt { get; private set; }
    public int AnniversaryDay { get; private set; }           // día del mes del aniversario (1–31)

    public static Subscription StartPendingPayment(CompanyId companyId, ModuleId moduleId, DateTimeOffset now) { /* ... */ }
    public void Activate(DateTimeOffset paidUntil) { /* ... */ }
    public void EnterGracePeriod(DateTimeOffset graceEndsAt) { /* ... */ }
    public void Expire() { /* ... */ }
    public void Cancel(string reason) { /* ... */ }           // respeta período pagado (Sección 8.4)
    public void Renew(DateTimeOffset nextCoverageEnd) { /* ... */ }
}
```

### 2.2. Agregado `License`

```csharp
// Cmp.Modules.Licenses.Domain/License.cs
public sealed class License : AggregateRoot
{
    public LicenseId Id { get; private set; }                 // UUID v7
    public CompanyId CompanyId { get; private set; }
    public SubscriptionId SubscriptionId { get; private set; } // lógica → cmp_subscriptions (R8)
    public ModuleId ModuleId { get; private set; }
    public LicenseStatus Status { get; private set; }         // PendingPayment | Active | Suspended | Expired
    public DateTimeOffset CoverageStartAt { get; private set; }
    public DateTimeOffset CoverageEndAt { get; private set; }

    public void Activate(DateTimeOffset coverageEnd) { /* ... */ }
    public void Suspend(string reason) { /* ... */ }          // mora o retiro comercial
    public void Expire() { /* ... */ }
    public void Reactivate(DateTimeOffset newCoverageEnd) { /* ... */ } // pago tardío
}
```

### 2.3. Agregado `ModuleRequest`

**Ubicación canónica:** `ModuleRequest` pertenece al dominio **Subscriptions** (`Cmp.Modules.Subscriptions.Domain`), cuyo agregado raíz es la suscripción que la solicitud pretende contratar. Su esquema físico canónico es **`cmp_subscriptions.module_requests`** (Documentos 02, Sección 3.6, y 03, Sección 4.1). La tabla física en `cmp_licenses.module_requests` del DDL del Documento 02, Sección 3.6, se considera **desalineada** con este documento y deberá migrarse a `cmp_subscriptions.module_requests` en la siguiente revisión del Documento 02; hasta entonces, la referencia lógica autoritativa es la de este documento.

```csharp
// Cmp.Modules.Subscriptions.Domain/ModuleRequest.cs
public sealed class ModuleRequest : AggregateRoot
{
    public ModuleRequestId Id { get; private set; }           // UUID v7
    public CompanyId CompanyId { get; private set; }
    public ModuleId ModuleId { get; private set; }
    public ModuleRequestStatus Status { get; private set; }   // Pending | Approved | Rejected | Cancelled
    public string? RejectionReason { get; private set; }      // obligatorio en Rejected (Sección 8.5)
    public Guid? RejectedBy { get; private set; }             // actor obligatorio en Rejected
    public DateTimeOffset? RejectedAt { get; private set; }   // fecha obligatoria en Rejected

    public static ModuleRequest Submit(CompanyId companyId, ModuleId moduleId) { /* ... */ }
    public void Approve(Guid approvedBy) { /* ... */ }        // NO activa licencia (invariante, Sección 4)
    public void Reject(Guid rejectedBy, string reason) { /* ... */ }
    public void Cancel(string reason) { /* ... */ }
}
```

Invariantes transversales:

1. **Prohibición de trials gratuitos (Sección 8.2):** no existe estado `Trial` ni cobertura gratuita; toda licencia nace `PendingPayment` y solo se activa con pago confirmado.
2. **Respeto del período pagado (Sección 8.4):** la cancelación de una suscripción o licencia nunca acorta la cobertura ya pagada; la licencia permanece `Active` hasta su `coverage_end_at` natural.
3. **Una solicitud `Approved` nunca activa por sí misma una licencia** (Sección 8.5): la activación requiere factura y confirmación de pago en `BillingDocuments`.
4. Todas las fechas son `timestamptz` UTC (Sección 23.5); los cálculos de aniversario se rigen por la Zona Horaria Comercial Oficial.

### 2.4. Máquinas de estados

**`Subscription`:**

Los estados de `Subscription` coinciden exactamente con la restricción `CHECK` del DDL del Documento 02, Sección 3.4: `PendingPayment | Active | Expired | Cancelled`. **No existe un estado `GracePeriod`**: durante el período de gracia la suscripción permanece en `Active` con `grace_period_ends_at IS NOT NULL` (y `coverage_end_at < now()`). Esta representación preserva la compatibilidad con el índice único parcial `ux_subscriptions_active_per_module` (`WHERE status IN ('PendingPayment','Active')`): la suscripción en gracia sigue siendo la única suscripción activa de su par (empresa, módulo) y ninguna nueva contratación puede duplicarla mientras la gracia esté abierta.

```mermaid
stateDiagram-v2
    [*] --> PendingPayment : Contratación / Renovación generada
    PendingPayment --> Active : Pago confirmado (BillingDocuments)
    PendingPayment --> Cancelled : Cancelación / no pago
    Active --> Active : Renovación pagada (nuevo período)
    Active --> Active : Entra en gracia (coverage_end_at vencido sin pago; grace_period_ends_at fijado)
    Active --> Active : Pago tardío confirmado (gracia cerrada, cobertura extendida)
    Active --> Expired : grace_period_ends_at vencido sin pago
    Expired --> [*]
    Cancelled --> [*]
    note right of Active
        El período de gracia NO es un estado:
        es Active con grace_period_ends_at IS NOT NULL
        (DDL Doc 02, Sección 3.4). La licencia
        permanece accesible durante la ventana.
    end note
```

**`License`:**

```mermaid
stateDiagram-v2
    [*] --> PendingPayment : Suscripción creada
    PendingPayment --> Active : Pago confirmado
    Active --> Suspended : Mora (gracia vencida) o retiro comercial
    Suspended --> Active : Regularización de pago
    Active --> Expired : coverage_end_at vencido sin pago
    Suspended --> Expired : Sin regularización
    Expired --> [*]
    note right of Suspended
        Suspensión por mora (Sección 10.2) o retiro
        comercial (Doc 06, Sección 3.2). Nunca se
        apaga infraestructura externa.
    end note
```

**`ModuleRequest`:**

```mermaid
stateDiagram-v2
    [*] --> Pending : Solicitud creada (producto satélite o Company Administrator)
    Pending --> Approved : CMP Admin aprueba
    Pending --> Rejected : CMP Admin rechaza (motivo + actor + fecha obligatorios)
    Pending --> Cancelled : Cancelación por la empresa o CMP Admin
    Approved --> [*] : Contratación en PendingPayment (no activa licencia)
    Rejected --> [*]
    Cancelled --> [*]
```

---

## 3. Ciclo de vida de renovación mensual, período de gracia y cálculo de aniversarios

### 3.1. Regencia temporal del `CMP Worker` (Secciones 8.1 y 23.5)

El `CMP Worker` ejecuta diariamente un job de ciclo de vida de suscripciones/licencias. Todos los cálculos de fechas se rigen por la **Zona Horaria Comercial Oficial** (Sección 23.5) para determinar el día comercial, mientras que toda persistencia se realiza en UTC `timestamptz`. El job es idempotente: re-ejecutarlo para el mismo día comercial no duplica efectos (clave de idempotencia `job_date + subscription_id`).

### 3.2. Los cuatro pasos del ciclo diario

| # | Paso | Condición de disparo | Efecto |
|---|---|---|---|
| 1 | **Generación anticipada de renovaciones** | `coverage_end_at - now() <= 15 días` (Zona Horaria Comercial Oficial) | Crea el nuevo período comercial en `PendingPayment` y emite evento para registrar la factura de renovación en `BillingDocuments` (Sección 8.3). Solo si el producto/módulo y la empresa siguen `Active` y la suscripción no está `Cancelled`. |
| 2 | **Transición a Período de Gracia** | `coverage_end_at` vencido sin pago confirmado | `Subscription` permanece en `Active` y se fija `grace_period_ends_at` (configurable, Sección 8.1); **no cambia de estado** (DDL Doc 02, Sección 3.4). La `License` permanece accesible durante la ventana. |
| 3 | **Corte por expiración** | `grace_period_ends_at` vencido sin pago | `Subscription` y `License` pasan a `Expired`/`Suspended`→`Expired`. **Sin extensión gratuita de cobertura.** |
| 4 | **Activación por pago tardío o puntual** | Confirmación de pago desde `BillingDocuments` | Extiende el período de cobertura y transiciona `License` a `Active` (pago puntual o tardío dentro de la gracia). |

Reglas complementarias:

- El paso 1 nunca genera renovación si el producto/módulo está `Retired` (Doc 06, Sección 3.2) o la empresa no está `Active`.
- El paso 3 emite `LicenseSuspended` (Push Revocation, Sección 11.8) para que los productos corten el acceso.
- El paso 4 reactiva la licencia desde la fecha de confirmación de pago hasta el próximo aniversario (Sección 8.1).

### 3.3. Cálculo de aniversarios y fin de mes (Sección 8.1)

El `anniversary_day` (1–31) se fija con el día de la primera activación. Al calcular el próximo `coverage_end_at`:

- **Día 31 en meses de 30 días:** el período vence el día 30 (último día del mes); el siguiente aniversario vuelve a ser el 31.
- **Día 31 (o 29/30) en febrero:** vence el último día del mes (28 o 29 según año bisiesto); el aniversario registrado no se altera.
- **Regla general:** `next_coverage_end = min(día_del_mes(anniversary_day), último_día_del_mes) + 1 mes`, calculado en la Zona Horaria Comercial Oficial y persistido en UTC.

```csharp
// Cmp.Modules.Subscriptions.Domain/AnniversaryCalculator.cs
public static class AnniversaryCalculator
{
    /// <summary>Calcula el próximo vencimiento de cobertura respetando el aniversario
    /// y la Zona Horaria Comercial Oficial (Secciones 8.1 y 23.5).</summary>
    public static DateTimeOffset NextCoverageEnd(
        int anniversaryDay, DateTimeOffset from, TimeZoneInfo commercialTz)
    {
        var local = TimeZoneInfo.ConvertTime(from, commercialTz);
        var target = new DateTime(local.Year, local.Month, 1, 23, 59, 59, DateTimeKind.Unspecified)
            .AddMonths(1);
        var day = Math.Min(anniversaryDay, DateTime.DaysInMonth(target.Year, target.Month));
        var localEnd = new DateTime(target.Year, target.Month, day, 23, 59, 59, DateTimeKind.Unspecified);
        return new DateTimeOffset(localEnd, commercialTz.GetUtcOffset(localEnd));
    }
}
```

Ejemplos: aniversario 31 en abril → vence 30/04 23:59:59 (hora comercial); aniversario 30 en febrero → vence 28/02 (o 29/02 en bisiesto); el `anniversary_day` almacenado nunca cambia.

---

## 4. Flujo completo de solicitud de módulos adicionales (Sección 8.5)

### 4.1. Diagrama de secuencia (7 pasos)

```mermaid
sequenceDiagram
    autonumber
    participant PS as Producto satélite
    participant API as CMP API (Subscriptions)
    participant ADM as CMP Admin
    participant BD as BillingDocuments
    participant W as CMP Worker
    participant L as Licenses

    Note over PS,API: Paso 1 — Solicitud
    PS->>API: POST /api/v1/module-requests (module_id, company_id)
    API->>API: Crea ModuleRequest (Pending)
    API-->>PS: 201 ModuleRequest (Pending)

    Note over ADM,API: Paso 2 — Revisión
    ADM->>API: Revisa la solicitud

    Note over API: Paso 3 — Decisión
    alt Aprobación
        ADM->>API: Approve (approvedBy)
        API->>API: ModuleRequest → Approved
        Note over API: Invariante: la aprobación NO activa licencia
    else Rechazo
        ADM->>API: Reject (motivo, actor, fecha obligatorios)
        API->>API: ModuleRequest → Rejected
    end

    Note over API: Paso 4 — Contratación
    API->>API: Crea Subscription (PendingPayment) + License (PendingPayment)

    Note over API,BD: Paso 5 — Asociación con factura externa
    API->>BD: Registra factura en BillingDocuments (referencia externa)

    Note over BD: Paso 6 — Confirmación de pago
    BD->>API: PaymentConfirmed (evento)

    Note over API,L: Paso 7 — Activación final
    API->>API: Subscription → Active (desde fecha de confirmación hasta próximo aniversario)
    API->>L: License.Activate(coverage_end = próximo aniversario)
    API->>OUT: LicenseActivated (Outbox)
```

### 4.2. Invariantes del flujo

1. **Una solicitud `Approved` nunca activa por sí misma una licencia:** la aprobación solo habilita la contratación en `PendingPayment`; la activación exige confirmación de pago (Sección 8.5, invariante 3 de la Sección 2.4).
2. La activación final inicia en la **fecha de confirmación de pago** y cubre hasta el **próximo aniversario** (Sección 8.1), no un mes calendario fijo.
3. El rechazo exige motivo, actor y fecha (Sección 8.5) y se notifica a los `Company Administrator` (Sección 15.1).
4. Todo el flujo se audita (Sección 14) y los eventos viajan por el Transactional Outbox (Sección 11.5).

---

## 5. Modelo exacto de *Signed License Lease* (72 h) y tolerancia offline

### 5.1. Estructura del payload firmado (Secciones 11.7 y 25.3)

El `SignedLicenseLease` es un **JWS compacto** (RFC 7515) firmado por CMP con clave asimétrica **ES256 (ECDSA P-256)** identificada por `kid` (misma infraestructura de firma y JWKS que los tokens, Doc 04, Sección 4.2). El producto satélite valida la firma localmente vía JWKS sin consultar a CMP (Sección 11.3).

```json
{
  "lease_id": "0193f1a2-...",
  "company_id": "0193c4d5-...",
  "product_id": "0193b2c3-...",
  "active_modules": [
    {
      "module_id": "0193d4e5-...",
      "license_id": "0193e6f7-...",
      "status": "Active",
      "coverage_end_at": "2027-01-31T23:59:59Z"
    }
  ],
  "effective_permissions": ["licenses.activate", "users.invite"],
  "temporary_permissions": [
    { "permission": "billing.register_payment", "expires_at": "2026-12-31T23:59:59Z" }
  ],
  "user_quota_limit": 25,
  "issued_at": "2026-12-04T10:00:00Z",
  "expires_at": "2026-12-07T10:00:00Z",
  "state_digest": "sha256:9f2c..."
}
```

| Campo | Contenido |
|---|---|
| `lease_id` | Identificador único del lease (UUID v7) |
| `company_id` / `product_id` | Empresa y producto del lease |
| `active_modules` | Lista de `module_id` con `license_id`, `status` y `coverage_end_at` de cada licencia activa |
| `effective_permissions` | Permisos efectivos compilados desde `Authorization` (Doc 05, Sección 2.2) |
| `temporary_permissions` | Permisos temporales con su `expires_at` explícito (Doc 05, Sección 4.1) |
| `user_quota_limit` | Cupo global de usuarios contratado y vigente (Sección 7.2; consumido por `Identity`, Doc 04) |
| `issued_at` / `expires_at` | Emisión y vencimiento: `expires_at = issued_at + 72h` (Sección 11.7) |
| `state_digest` | Hash SHA-256 del estado autoritativo, para detección de drift vía Sync Digest (Sección 11.8) |

### 5.2. Regla de vencimiento efectivo en el producto satélite

$$\text{ExpiraciónReal} = \min(\text{lease.expires\_at}, \text{license.coverage\_end\_at})$$

El producto satélite calcula la expiración real de cada módulo como el **mínimo** entre el vencimiento del lease (72 h) y el `coverage_end_at` de la licencia. Garantía: **un lease de 72 h nunca extiende una licencia más allá de su período pagado**. Si la licencia vence antes que el lease, el producto corta el acceso al vencimiento de la licencia aunque el lease siga criptográficamente válido.

### 5.3. Renovación e invalidación

| Mecanismo | Detalle |
|---|---|
| Renovación periódica | El producto renueva el lease cada **12–24 h** en operación normal (llamada autenticada a CMP); CMP recompila permisos, cupo y estado de licencias y firma un lease nuevo. |
| Invalidación inmediata | Ante suspensión por mora, retiro comercial o revocación, CMP emite `LicenseSuspended` (Sección 11.8) vía **Push Revocation** (webhook de alta prioridad); el producto invalida el lease en memoria de inmediato, sin esperar su vencimiento natural. |
| Indisponibilidad de CMP | El producto opera con el último lease válido hasta su expiración real (máx. 72 h); no se permiten nuevas activaciones ni renovaciones durante la indisponibilidad (Sección 11.7). |
| Divergencia | Ante reconexión, prevalece el estado autoritativo de CMP; el `state_digest` permite detectar drift (Sección 11.8). |

---

## 6. Contratos, Integration Events, endpoints REST y matriz de pruebas

### 6.1. Contratos públicos de solo lectura

```csharp
// Cmp.Modules.Subscriptions.PublicApi/ISubscriptionsApi.cs
namespace Cmp.Modules.Subscriptions.PublicApi;

/// <summary>Contrato público en memoria del módulo Subscriptions (Doc 01, Sección 4.2).</summary>
public interface ISubscriptionsApi
{
    Task<SubscriptionSummaryDto?> GetByIdAsync(Guid subscriptionId, CancellationToken ct = default);
    Task<IReadOnlyList<SubscriptionSummaryDto>> GetByCompanyAsync(Guid companyId, CancellationToken ct = default);
    Task<bool> HasActiveSubscriptionAsync(Guid companyId, Guid moduleId, CancellationToken ct = default);

    /// <summary>Cupo global de usuarios contratado y vigente para la empresa (Sección 7.2).
    /// Consumido por Identity para validar el límite en invitaciones (Doc 04, Sección 5.1).</summary>
    Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default);
}

public sealed record SubscriptionSummaryDto(
    Guid Id, Guid CompanyId, Guid ModuleId, string Status,
    DateTimeOffset CoverageStartAt, DateTimeOffset CoverageEndAt, DateTimeOffset? GracePeriodEndsAt);

// Cmp.Modules.Licenses.PublicApi/ILicensesApi.cs
public interface ILicensesApi
{
    Task<LicenseSummaryDto?> GetByIdAsync(Guid licenseId, CancellationToken ct = default);
    Task<IReadOnlyList<LicenseSummaryDto>> GetActiveByCompanyAsync(Guid companyId, CancellationToken ct = default);
    Task<bool> HasActiveLicenseAsync(Guid companyId, Guid moduleId, CancellationToken ct = default);
    Task<SignedLicenseLeaseDto> IssueLeaseAsync(Guid companyId, Guid productId, CancellationToken ct = default);
}

public sealed record LicenseSummaryDto(
    Guid Id, Guid CompanyId, Guid SubscriptionId, Guid ModuleId, string Status,
    DateTimeOffset CoverageStartAt, DateTimeOffset CoverageEndAt);
```

Consumidores: `Identity` (cupo de usuarios), `Authorization` (licencias activas como condición de capacidades), `BillingDocuments` (eventos de pago), `Integrations` (lease para productos satélite). Ambos contratos son de **solo lectura**.

### 6.2. Integration Events (Outbox, Sección 11.5)

| Evento | Disparador | Consumidores |
|---|---|---|
| `LicenseActivated` | Activación por pago (puntual o tardío) | Productos satélite (webhook), Notifications, Audit |
| `LicenseSuspended` | Mora (gracia vencida), retiro comercial o revocación | **Push Revocation** (Sección 11.8), Notifications, Audit |
| `SubscriptionRenewed` | Renovación pagada (nuevo período) | BillingDocuments, Notifications, Audit |

Todos con JSON Schema versionado (Sección 11.4), sin PII (Sección 14), persistidos en el Outbox dentro de la transacción del comando.

### 6.3. Endpoints REST

Los endpoints se exponen mediante `MapSubscriptionsEndpoints`, `MapLicenseEndpoints` y `MapModuleRequestEndpoints` (`this IEndpointRouteBuilder`) (Doc 01, Sección 4.1). Todos validan aislamiento `CompanyId` (Doc 03, Sección 4.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/subscriptions` | Company Administrator (propia empresa); CMP Admin | `200` | `403` |
| `POST` | `/api/v1/subscriptions` | CMP Admin (contratación directa) | `201` PendingPayment | `400`, `403`, `409` (suscripción activa duplicada) |
| `POST` | `/api/v1/subscriptions/{id}/cancel` | **CMP Admin (exclusivo)** | `200` (respeta período pagado) | `403`, `404` |
| `GET` | `/api/v1/licenses` | Company Administrator (propias); CMP Admin | `200` | `403` |
| `POST` | `/api/v1/licenses/lease` | Producto satélite (M2M) o usuario con contexto | `200` JWS firmado | `401`, `403` (sin licencias activas) |
| `GET` | `/api/v1/module-requests` | CMP Admin (cola de revisión); Company Administrator (propias) | `200` | `403` |
| `POST` | `/api/v1/module-requests` | Producto satélite (M2M); Company Administrator | `201` Pending | `400`, `403`, `409` (solicitud pendiente duplicada) |
| `POST` | `/api/v1/module-requests/{id}/approve` | CMP Admin | `200` → contratación PendingPayment | `403`, `404`, `409` |
| `POST` | `/api/v1/module-requests/{id}/reject` | CMP Admin | `200` (motivo + actor + fecha obligatorios) | `400` (sin motivo), `403`, `404` |
| `POST` | `/api/v1/module-requests/{id}/cancel` | Company Administrator; CMP Admin | `204` | `403`, `404` |

Notas:

- `POST /api/v1/subscriptions/{id}/cancel` es **exclusivo de CMP Admin** (constitution.md v0.2.1, Sección 8.4: *"Solamente CMP Admin podrá cancelar suscripciones"*). `Company Administrator` recibe `403`; la cancelación respeta el período pagado (invariante 2, Sección 2.4).
- `POST /api/v1/licenses/lease` compila el lease (Sección 5) y lo firma con ES256; exige autenticación válida (M2M o token contextual) y licencias activas.
- Los endpoints de suscripciones/licencias validan `CompanyId` del claim (404 anti-enumeración, Doc 03, Sección 5.1).
- Toda operación de escritura se audita (Sección 14).

### 6.4. Matriz de pruebas

**Pruebas unitarias (dominio):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Activación sin pago confirmado | `InvalidOperationException` (prohibición de trials, Sección 8.2) |
| U2 | Cancelación de suscripción activa con período pagado | La licencia permanece `Active` hasta `coverage_end_at` (Sección 8.4) |
| U3 | `ModuleRequest.Approve` | Estado `Approved`; **no** crea licencia activa |
| U4 | `ModuleRequest.Reject` sin motivo/actor/fecha | `ValidationException` (Sección 8.5) |
| U5 | Aniversario 31 en abril | `coverage_end_at` = 30/04 23:59:59 hora comercial |
| U6 | Aniversario 30 en febrero (año no bisiesto) | `coverage_end_at` = 28/02; `anniversary_day` sigue 30 |
| U7 | Aniversario 29 en febrero bisiesto | `coverage_end_at` = 29/02 |
| U8 | Renovación anticipada con módulo `Retired` | No genera nuevo período ni factura |
| U9 | Renovación anticipada con empresa `Suspended` | No genera renovación |
| U10 | `License.Suspend` por mora | Emite `LicenseSuspended` (Push Revocation) |
| U11 | Expiración real del lease | `min(lease.expires_at, license.coverage_end_at)` |
| U12 | Lease con licencia vencida incluida | El producto no extiende cobertura más allá de `coverage_end_at` |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Ciclo completo: contratación → pago → activación | `Subscription` y `License` `Active`; `LicenseActivated` en Outbox |
| I2 | Job diario genera renovación 15 días antes | Nueva suscripción `PendingPayment` + factura en BillingDocuments |
| I3 | Renovación con producto `Retired` | Sin generación (Doc 06, Sección 3.2) |
| I4 | Vencimiento de `coverage_end_at` sin pago | Gracia activada con `grace_period_ends_at`; licencia accesible |
| I5 | Vencimiento de gracia sin pago | `Subscription`/`License` `Expired`; `LicenseSuspended` emitido |
| I6 | Pago tardío dentro de la gracia | `License` → `Active` hasta próximo aniversario |
| I7 | Pago tardío tras expiración | Reactivación desde fecha de confirmación de pago |
| I8 | Idempotencia del job diario | Re-ejecución no duplica renovaciones ni transiciones |
| I9 | Flujo de 7 pasos completo | `ModuleRequest` Approved → contratación → pago → `LicenseActivated` |
| I10 | Aprobación de solicitud sin pago posterior | Licencia permanece `PendingPayment` (invariante) |
| I11 | Lease firmado validado por producto vía JWKS | Firma válida con `kid`; campos completos |
| I12 | Lease con licencia que vence antes que el lease | Producto corta acceso en `coverage_end_at` |
| I13 | `LicenseSuspended` vía Push Revocation | Producto invalida lease inmediatamente |
| I14 | Indisponibilidad de CMP con lease vigente | Producto opera hasta expiración real; sin nuevas activaciones |
| I15 | Usuario de empresa A solicita lease de empresa B | `404` (aislamiento RLS) |
| I16 | Renovación con empresa `Suspended` | No se genera renovación |
| I17 | `Company Administrator` invoca `POST /api/v1/subscriptions/{id}/cancel` | `403` (cancelación exclusiva de CMP Admin, Sección 8.4) |

**Criterios de aceptación generales:**

- Las pruebas de prohibición de trials (U1, I1), respeto del período pagado (U2, I1) y expiración real del lease (U11–U12, I12) son bloqueantes en CI/CD (Sección 22.3).
- Ninguna transición a `Active` ocurre sin confirmación de pago de `BillingDocuments` (verificado en todas las pruebas de activación).
- El job diario es idempotente y determinista respecto a la Zona Horaria Comercial Oficial (verificado con fechas límite de fin de mes).

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 8.1 Renovación mensual, gracia configurable, aniversarios | Secciones 2.1, 3.2, 3.3 |
| 8.2 Prohibición de trials gratuitos | Sección 2.4 (invariante 1) |
| 8.3 Generación anticipada de renovaciones (15 días) | Sección 3.2 (paso 1) |
| 8.4 Respeto del período pagado ante cancelación | Sección 2.4 (invariante 2); cancelación exclusiva de CMP Admin en Sección 6.3 |
| 8.5 Solicitud de módulos adicionales (7 pasos) | Sección 4 |
| 10.2 Suspensión por mora | Secciones 2.2, 3.2 (paso 3) |
| 11.7 Signed License Lease 72 h, tolerancia offline | Sección 5 |
| 11.8 Push Revocation (`LicenseSuspended`) | Secciones 3.2, 5.3 |
| 11.5 Outbox transaccional | Secciones 4.2, 6.2 |
| 23.5 UTC `timestamptz` + Zona Horaria Comercial Oficial | Secciones 2.4, 3.1, 3.3 |
| 25.3 Parámetros de leases | Sección 5.1 |
| 7.2/7.3 Cupo global de usuarios | Sección 6.1 (`GetUserQuotaLimitAsync`) |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 8 de la Sección 26 (BillingDocuments), desarrollado en el Documento 08.

---

**Fin de la Especificación de Arquitectura N.º 07 — CMP v0.2.1**
