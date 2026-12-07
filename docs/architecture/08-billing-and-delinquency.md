# CMP — Facturas Externas y Mora

**Especificación de Arquitectura N.º 08**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–07 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 8 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio de facturas externas (`Cmp.Modules.BillingDocuments.Domain`)
3. Invariantes estrictas del agregado `Invoice`
4. Algoritmo de validación de cobertura ante anulación de facturas (Sección 9.4)
5. Motor de cálculo de estado comercial y política de mora (Secciones 10.1–10.3, 25.3)
6. Flujo de reactivación automática (Sección 10.3)
7. Contratos públicos (`IBillingApi`), Integration Events, endpoints REST y matriz de pruebas
8. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del dominio **BillingDocuments** (`Cmp.Modules.BillingDocuments`) y del motor de cálculo de estado comercial y mora, conforme a las Secciones 2.2, 9, 10 y 25.3 de la constitución v0.2.1 y a los Documentos 01–07 (Aprobados). Cubre:

- Agregado `Invoice` con ítems de cobertura y trazabilidad de reemplazos.
- Invariantes estrictas: prohibición de campos monetarios, inmutabilidad, activación solo por pago confirmado, anulación de facturas pagadas restringida a `CMP Admin Full`.
- Algoritmo exacto de validación de cobertura ante anulación (huecos de cobertura y suspensión inmediata de licencias).
- Los 4 estados comerciales de una empresa, su jerarquía de prioridad y la política de mora (1 vs. 2+ facturas vencidas).
- Flujo de reactivación automática sin extensión gratuita de períodos vencidos.
- Contratos públicos, Integration Events en Outbox, endpoints REST y matriz de pruebas.

Este documento **no** define: el ciclo de vida de suscripciones y licencias (Doc 07), la ejecución de la suspensión/reactivación de la empresa (Doc 03, `Companies` como ejecutor) ni cualquier aspecto monetario, fiscal o contable (Sección 2.2 de la constitución: CMP no emite facturas fiscales, no calcula impuestos, no procesa pagos, no administra importes, monedas ni métodos de pago).

---

## 2. Modelo de dominio de facturas externas (`Cmp.Modules.BillingDocuments.Domain`)

### 2.1. Agregado `Invoice`

```csharp
// Cmp.Modules.BillingDocuments.Domain/Invoice.cs
public sealed class Invoice : AggregateRoot
{
    public InvoiceId Id { get; private set; }                 // UUID v7
    public CompanyId CompanyId { get; private set; }          // lógica → cmp_companies (R8, Doc 02)
    public string ExternalDocumentRef { get; private set; }   // documento externo (Sección 9.1)
    public DateTimeOffset IssuedAt { get; private set; }      // timestamptz UTC
    public DateTimeOffset DueAt { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }       // fecha efectiva de pago (Sección 9.3)
    public InvoiceStatus Status { get; private set; }         // Pending | Paid | Anulada
    private readonly List<InvoiceItem> _items = new();
    public IReadOnlyList<InvoiceItem> Items => _items;

    public static Invoice Register(CompanyId companyId, string externalDocumentRef,
        DateTimeOffset issuedAt, DateTimeOffset dueAt, IEnumerable<InvoiceItemData> items) { /* ... */ }

    /// <summary>Confirmación de pago (Sección 9.3). Único disparador de activación de licencias.</summary>
    public void MarkAsPaid(DateTimeOffset paidAt, Guid performedBy) { /* ... */ }

    /// <summary>Anulación con motivo (Sección 9.4). Nunca edita la factura; conserva el original.</summary>
    public void Void(string reason, Guid performedBy, DateTimeOffset performedAt) { /* ... */ }
}
```

### 2.2. Entidad `InvoiceItem`

```csharp
// Cmp.Modules.BillingDocuments.Domain/InvoiceItem.cs
public sealed class InvoiceItem : Entity
{
    public InvoiceItemId Id { get; private set; }             // UUID v7
    public InvoiceId InvoiceId { get; private set; }
    public CompanyId CompanyId { get; private set; }          // RLS propia (Doc 02, Sección 3.5)
    public SubscriptionId SubscriptionId { get; private set; } // lógica → cmp_subscriptions (R8)
    public ModuleId ModuleId { get; private set; }            // lógica → cmp_modules (R8)
    public DateTimeOffset CoverageStartAt { get; private set; }  // inicio de cobertura (Sección 9.1)
    public DateTimeOffset CoverageEndAt { get; private set; }    // fin de cobertura, exclusivo: [start, end)
}
```

Cada ítem registra el **período de cobertura** `[coverage_start_at, coverage_end_at)` que la factura sustenta para una suscripción/módulo (Sección 9.1). Estos períodos son la base de la validación de huecos de cobertura (Sección 4) y del cálculo del estado comercial (Sección 5).

### 2.3. Entidad `InvoiceReplacement`

```csharp
// Cmp.Modules.BillingDocuments.Domain/InvoiceReplacement.cs
public sealed class InvoiceReplacement : Entity
{
    public InvoiceReplacementId Id { get; private set; }      // UUID v7
    public InvoiceId OriginalInvoiceId { get; private set; }
    public InvoiceId ReplacementInvoiceId { get; private set; }
    public string Reason { get; private set; }                // motivo obligatorio (Sección 9.4)
    public Guid PerformedBy { get; private set; }             // actor obligatorio
    public DateTimeOffset PerformedAt { get; private set; }
}
```

Relación 1:1 por original (índice único `ux_invoice_replacements_original`, Doc 02, Sección 3.5): una factura anulada se reemplaza exactamente una vez; el reemplazo es una factura nueva e independiente.

### 2.4. Máquina de estados de `Invoice`

```mermaid
stateDiagram-v2
    [*] --> Pending : Registro de factura externa (CMP Admin)
    Pending --> Paid : MarkAsPaid (CMP Admin, Sección 9.3)
    Pending --> Anulada : Void (motivo + actor; reemplazo obligatorio)
    Paid --> Anulada : Void (solo CMP Admin Full, confirmación administrativa especial, Sección 9.4)
    Anulada --> [*]
    note right of Anulada
        Anular no significa reembolsar (Sección 9.4).
        La factura nunca se edita: toda corrección
        exige anulación + factura de reemplazo enlazada.
    end note
```

La transición `Paid → Anulada` exige confirmación administrativa especial (re-autenticación/step-up MFA del `CMP Admin Full`, Doc 05, Sección 3.1) y auditoría reforzada (Doc 05, prueba I15).

---

## 3. Invariantes estrictas del agregado `Invoice`

**I-1. Prohibición absoluta de campos monetarios (Secciones 2.2, 9.1, 9.3).** El agregado `Invoice` y sus entidades no contienen importes, monedas, impuestos, saldos, descuentos ni métodos de pago. El DDL del Doc 02 (Sección 3.5) lo refleja: `cmp_billing.invoices` solo persiste referencia externa, fechas y estado. Cualquier intento de introducir un campo monetario en el dominio, los contratos o los eventos es un defecto de arquitectura bloqueante. CMP no es un sistema contable ni de facturación fiscal.

**I-2. Inmutabilidad (Sección 9.4).** Una factura registrada **nunca se edita**: no existen métodos de mutación de `ExternalDocumentRef`, `IssuedAt`, `DueAt` ni `Items` sobre una factura ya persistida. Toda corrección sigue el ritual exacto: (1) anular el registro con motivo obligatorio, (2) conservar el original intacto, (3) crear un nuevo registro, (4) enlazar original y reemplazo mediante `InvoiceReplacement`. La anulación sin factura de reemplazo solo procede cuando no hay corrección que emitir (p. ej., factura duplicada o emitida por error a empresa equivocada); si hay corrección, el reemplazo es obligatorio.

**I-3. La factura por sí sola nunca activa licencias (Secciones 9.2, 8.2).** El registro de una factura (`Register`) y su estado `Pending` no producen ningún efecto sobre `Licenses` ni `Subscriptions`. La activación ocurre **únicamente** al confirmar el pago (`MarkAsPaid`), que emite `InvoicePaid` y habilita la activación en `Subscriptions`/`Licenses` (Doc 07, Sección 3.2, paso 4). Una solicitud `Approved` + factura `Pending` sigue sin activar nada.

**I-4. Anulación de factura `Paid` exclusiva de `CMP Admin Full` (Secciones 9.4, 6.7; Doc 05, Sección 3.1).** Anular una factura en estado `Pending` corresponde a `CMP Admin` (Operacional o Full). Anular una factura que ya está `Paid` es una **confirmación administrativa especial** reservada a `CMP Admin Full`, con auditoría reforzada. `CMP Admin Operational` y `Company Administrator` reciben `403`. Anular no significa reembolsar: no se generan reembolsos, notas de crédito ni ajustes monetarios; solo se retira la validez del registro y se evalúan los huecos de cobertura (Sección 4).

**I-5. Integridad de cobertura (Sección 9.1).** Todo ítem cumple `coverage_end_at > coverage_start_at` (CHECK del DDL) y su `subscription_id` pertenece a la misma `company_id` de la factura. Un ítem sin suscripción asociada no existe: todo concepto se ancla a una suscripción/módulo.

**I-6. Fechas en UTC `timestamptz` (Sección 23.5).** `IssuedAt`, `DueAt`, `PaidAt` y los períodos de cobertura se persisten en UTC; la evaluación de vencimientos para la mora se rige por la Zona Horaria Comercial Oficial para determinar el día comercial (Sección 25.3), con persistencia UTC.

**I-7. Idempotencia de comandos.** `MarkAsPaid` sobre una factura ya `Paid` es idempotente (no re-emite `InvoicePaid` con otra fecha). `Void` sobre una factura ya `Anulada` es idempotente. `Register` rechaza `external_document_ref` duplicado vigente por empresa (`409`).

---

## 4. Algoritmo de validación de cobertura ante anulación de facturas (Sección 9.4)

### 4.1. Definición del problema

Al anular una factura (`Pending` o `Paid`), sus ítems dejan de sustentar cobertura. Para cada ítem `(subscription_id, [coverage_start_at, coverage_end_at))` debe determinarse si **otra factura válida** de la misma suscripción cubre el mismo intervalo. Si queda algún intervalo temporal descubierto y la licencia de esa suscripción está actualmente `Active`, la licencia se **suspende inmediatamente** (`InvoiceVoidedCoverageGap` / `LicenseSuspended`), sin reembolsos ni ajustes monetarios.

**Factura válida para sustentar cobertura activa:** estado **`Paid`** (no `Anulada`). Al anular una factura, **únicamente otras facturas en estado `Paid`** sustentan la cobertura de licencias `Active`: una factura `Pending` impaga no cubre ninguna licencia activa, en garantía de la Sección 8.2 (toda licencia exige confirmación de pago) y de la invariante I-3 (la factura por sí sola nunca activa). Las facturas `Pending` se excluyen del universo de cobertura; su único rol es el cálculo del estado comercial y la mora (Sección 5).

### 4.2. Algoritmo exacto

```csharp
// Cmp.Modules.BillingDocuments.Application/CoverageGapDetector.cs
public static class CoverageGapDetector
{
    /// <summary>Calcula los intervalos de cobertura que quedan descubiertos para cada
    /// ítem de la factura anulada, tras excluir la factura anulada del universo válido.</summary>
    /// <returns>Por suscripción, la lista de intervalos descubiertos (vacía = sin hueco).</returns>
    public static IReadOnlyDictionary<Guid, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>>
        DetectCoverageGaps(
            Invoice voidedInvoice,
            IReadOnlyCollection<InvoiceItem> allItemsOfAffectedSubscriptions, // facturas Paid restantes (única cobertura válida)
            DateTimeOffset now)
    {
        var gaps = new Dictionary<Guid, List<(DateTimeOffset, DateTimeOffset)>>();

        foreach (var item in voidedInvoice.Items)
        {
            // 1. Intervalos de las OTRAS facturas válidas de la misma suscripción
            //    que se solapen con el intervalo del ítem anulado.
            var covering = allItemsOfAffectedSubscriptions
                .Where(i => i.SubscriptionId == item.SubscriptionId)
                .Where(i => i.CoverageStartAt < item.CoverageEndAt && item.CoverageStartAt < i.CoverageEndAt)
                .Select(i => (i.CoverageStartAt, i.CoverageEndAt))
                .ToList();

            // 2. Restar la cobertura ajena del intervalo del ítem anulado.
            var uncovered = Subtract(item.CoverageStartAt, item.CoverageEndAt, covering);

            // 3. Solo importa el hueco que alcanza al presente o futuro:
            //    el pasado ya consumido no se repara (sin reembolsos ni ajustes).
            var relevant = uncovered.Where(g => g.End > now).ToList();
            if (relevant.Count > 0)
                gaps[item.SubscriptionId.Value] = relevant;
        }
        return gaps;
    }
}
```

`Subtract(start, end, intervals)` es la resta de intervalos clásica: ordena los intervalos de cobertura por inicio, recorre el intervalo `[start, end)` y devuelve los subintervalos no cubiertos. La intersección se evalúa en semi-abierto `[a, b)`: dos períodos `[a, b)` y `[b, c)` son contiguos y **no** dejan hueco.

### 4.3. Procedimiento completo de anulación (`VoidInvoiceCommand`)

```mermaid
sequenceDiagram
    autonumber
    participant ADM as CMP Admin (Full si Paid)
    participant API as CMP API (BillingDocuments)
    participant DB as PostgreSQL (cmp_billing)
    participant L as Licenses (evento)
    participant OUT as Outbox

    ADM->>API: POST /api/v1/invoices/{id}/void (reason)
    API->>API: Valida actor (Paid ⇒ solo CMP Admin Full, I-4)
    API->>DB: Invoice.Void(reason, actor, now) → Anulada
    API->>DB: Inserta InvoiceReplacement (si hay reemplazo)
    API->>API: DetectCoverageGaps sobre ítems de la factura anulada
    alt Existe hueco de cobertura para licencia Active
        API->>OUT: InvoiceVoidedCoverageGap (subscription_ids con hueco)
        API->>OUT: LicenseSuspended (Push Revocation, Sección 11.8)
        Note over L: Licenses suspende las licencias afectadas<br/>inmediatamente, sin reembolsos ni ajustes
    else Sin hueco (otra factura válida cubre el período)
        API->>OUT: InvoiceVoided (sin efecto sobre licencias)
    end
    API->>OUT: InvoiceVoided (Outbox, misma transacción)
```

Reglas del procedimiento:

1. La anulación y la evaluación de huecos ocurren en la **misma transacción** (Outbox transaccional, Sección 11.5): no existe ventana en la que la factura esté anulada y los huecos no evaluados.
2. La suspensión afecta únicamente a licencias cuyo intervalo descubierto intersecta su cobertura vigente y cuyo estado sea `Active`. Licencias ya `Expired`, `Suspended` o `PendingPayment` no cambian de estado.
3. **Sin reembolsos ni ajustes monetarios** (Sección 9.4): el único efecto comercial es la suspensión de licencias descubiertas.
4. Si el hueco se cubre posteriormente con una nueva factura pagada, la reactivación sigue el flujo normal de pago (Doc 07, paso 4); no es automática por la anulación.
5. Toda la operación se audita con el motivo, el actor y los identificadores de original/reemplazo (Sección 14).

---

## 5. Motor de cálculo de estado comercial y política de mora (Secciones 10.1, 10.2, 10.3 y 25.3)

### 5.1. Los 4 estados comerciales y su jerarquía

El motor calcula automáticamente el estado comercial de cada empresa (Sección 10.1). La jerarquía de prioridad es estricta:

**`En mora` > `Pendiente` > `Al día` > `Sin actividad`**

| Estado | Definición exacta | Condición sobre facturas | Condición sobre suscripciones/licencias |
|---|---|---|---|
| `En mora` | Empresa con **1 o más facturas vencidas e impagas** | Existe ≥ 1 factura con `status = 'Pending' AND due_at < now()` | Cualquier estado de suscripciones |
| `Pendiente` | Empresa sin facturas vencidas, pero con deuda vigente no vencida | 0 facturas vencidas; existe ≥ 1 factura `Pending` con `due_at >= now()` | Cualquier estado de suscripciones |
| `Al día` | Empresa con suscripciones/licencias activas y toda su deuda pagada | 0 facturas `Pending` (todas `Paid`, salvo `Anulada`) | Existe ≥ 1 suscripción/licencia `Active` |
| `Sin actividad` | Empresa sin relación comercial vigente | 0 facturas `Pending` | 0 suscripciones/licencias `Active` |

La evaluación es determinista y se resuelve en cascada por prioridad: primero se evalúa `En mora`; si no aplica, `Pendiente`; si no aplica, `Al día` si hay actividad activa; en caso contrario, `Sin actividad`.

### 5.2. Política de mora: 1 factura vencida vs. 2 o más (Sección 10.2)

La distinción crítica de la política de mora es la **cantidad** de facturas vencidas e impagas:

| Situación | Estado comercial | Efecto sobre accesos y licencias | Evento |
|---|---|---|---|
| **Exactamente 1 factura vencida e impaga** (`status = 'Pending' AND due_at < now()`) | `En mora` | **Mantiene accesos y licencias** durante el período de gracia configurable (Sección 10.2; gracia definida en Sección 8.3 y Doc 07, Sección 3.2). La licencia permanece `Active` mientras la suscripción esté en gracia (`Active` con `grace_period_ends_at IS NOT NULL`). | Ninguno de suspensión; el estado comercial se expone vía `CompanyDelinquencyTriggered` (nivel `GracePeriod`) |
| **2 o más facturas vencidas e impagas** | `En mora` (agravado) | **Suspensión inmediata de toda la empresa**: `CompanyDelinquencyThresholdExceeded` → handler del Worker → `SuspendCompanyForDelinquencyCommand` hacia `Companies` (Doc 03, Sección 4.2), bloqueo de todos los accesos y suspensión de todas las licencias. La suspensión es a nivel `Company`, no por módulo. | `CompanyDelinquencyThresholdExceeded` + `CompanyDelinquencyTriggered` + `LicenseSuspended` (todas las licencias) |

Reglas complementarias:

- El umbral de disparo es **estrictamente ≥ 2 facturas vencidas e impagas**; con 1 sola, la empresa nunca se suspende por mora, solo pierde la licencia afectada si su gracia individual vence (Doc 07, paso 3).
- Las facturas de renovación se generan con 15 días de antelación (Sección 8.3, Doc 07, paso 1) para dar margen al pago antes del vencimiento y del período de gracia.
- La suspensión por mora es distinta de la baja `Deactivated` (Sección 10.4, Doc 03): la mora es reversible automáticamente; la baja exige intervención administrativa.
- Una empresa `Deactivated` no recibe evaluación de mora (Doc 03, invariante 3).

### 5.3. Implementación del motor (`CommercialStatusEngine`)

```csharp
// Cmp.Modules.BillingDocuments.Application/CommercialStatusEngine.cs
public sealed record CommercialStatusEvaluation(
    CommercialStatus Status,
    int OverdueUnpaidInvoices,
    int PendingNotDueInvoices,
    bool CompanySuspended);

public enum CommercialStatus { EnMora, Pendiente, AlDia, SinActividad }

public static class CommercialStatusEngine
{
    /// <summary>Evaluación determinista del estado comercial (Secciones 10.1–10.2, 25.3).
    /// `now` se determina en la Zona Horaria Comercial Oficial para el día comercial,
    /// con comparación de timestamps en UTC (Sección 23.5).</summary>
    public static CommercialStatus Evaluate(
        bool hasActiveSubscriptionsOrLicenses,
        IReadOnlyCollection<Invoice> invoices,
        DateTimeOffset now)
    {
        var overdue = invoices.Where(i => i.Status == InvoiceStatus.Pending && i.DueAt < now).ToList();
        var pendingNotDue = invoices.Where(i => i.Status == InvoiceStatus.Pending && i.DueAt >= now).ToList();

        if (overdue.Count >= 1) return CommercialStatus.EnMora;        // prioridad máxima
        if (pendingNotDue.Count >= 1) return CommercialStatus.Pendiente;
        if (hasActiveSubscriptionsOrLicenses) return CommercialStatus.AlDia;
        return CommercialStatus.SinActividad;
    }
}
```

El `CMP Worker` ejecuta el job **`CommercialStatusEvaluationJob`** con frecuencia horaria (y bajo demanda ante cada `InvoiceRegistered`, `InvoicePaid` e `InvoiceVoided`), con clave de idempotencia `evaluation_date + company_id`. El job:

1. Calcula el estado comercial de cada empresa `Active` o `Suspended`.
2. Detecta la transición de umbral: al pasar de 1 a **2+ facturas vencidas e impagas**, emite `CompanyDelinquencyThresholdExceeded` (que el handler del Worker traduce en `SuspendCompanyForDelinquencyCommand` hacia `Companies`, Doc 03) y `LicenseSuspended` para todas las licencias `Active` de la empresa.
3. Emite `CompanyDelinquencyTriggered` cuando una empresa entra en `En mora` (transición desde otro estado) y `CompanyDelinquencyResolved` cuando sale de ella (Sección 6).
4. Persiste el estado calculado en `cmp_companies.commercial_status` (columna derivada, Doc 03) o lo expone por consulta; el estado comercial **no** es un campo editable manualmente.

### 5.4. Exposición del estado comercial

El estado comercial se expone:

- Vía endpoint REST `GET /api/v1/companies/{id}/commercial-status` (Sección 7.3).
- Vía `IBillingApi.GetCommercialStatusAsync` para consumo interno de módulos (Sección 7.1).
- Vía eventos `CompanyDelinquencyTriggered` / `CompanyDelinquencyResolved` para productos satélite y `Notifications`.

---

## 6. Flujo de reactivación automática (Sección 10.3)

### 6.1. Disparador

Al registrar el pago de facturas vencidas de modo que la empresa deje de tener **2 o más facturas vencidas e impagas** (o regularice su deuda según política), el motor emite automáticamente `CompanyDelinquencyRegularized`, que el handler del `CMP Worker` traduce en `ReactivateCompanyFromDelinquencyCommand` hacia `Companies` (Doc 03: transición `Suspended → Active`, automática, Sección 10.3). No interviene ningún actor manual: la reactivación es consecuencia directa de la regularización.

```mermaid
sequenceDiagram
    autonumber
    participant ADM as CMP Admin
    participant BD as BillingDocuments
    participant W as CMP Worker (motor de mora)
    participant C as Companies
    participant L as Licenses
    participant OUT as Outbox

    ADM->>BD: MarkAsPaid (factura vencida #1)
    BD->>W: InvoicePaid (Outbox)
    W->>W: Re-evalúa: 1 factura vencida restante (< 2)
    W->>OUT: CompanyDelinquencyRegularized (evento)
    W->>C: ReactivateCompanyFromDelinquencyCommand → Companies: Suspended → Active (automática, Sección 10.3)
    W->>L: Reactiva licencias con coverage_end_at vigente
    W->>OUT: CompanyDelinquencyResolved + LicenseActivated
    Note over L: Solo licencias dentro de períodos pagados.<br/>No se regalan ni extienden períodos vencidos sin pago.
```

### 6.2. Reglas de reactivación de licencias

1. **Reactivación selectiva:** únicamente se reactivan las licencias cuyo `coverage_end_at` siga vigente (`coverage_end_at > now()`). Una licencia cuyo período pagado ya venció **no** se reactiva: permanece `Expired`/`Suspended` hasta que se registre y pague una nueva factura que cubra un nuevo período (Doc 07, paso 4).
2. **Sin extensión gratuita:** no se regalan ni extienden períodos vencidos sin pago (Sección 10.3). La cobertura reactivada es exactamente la que las facturas pagadas sustentan; el hueco temporal entre vencimiento y pago no se compensa.
3. **Reactivación de accesos:** `Companies` levanta el bloqueo de accesos al transicionar a `Active`; las sesiones revocadas durante la suspensión requieren nuevo login (Doc 03).
4. **Idempotencia:** si la empresa ya está `Active`, `ReactivateCompanyFromDelinquency` es un no-op; `CompanyDelinquencyResolved` se emite una sola vez por transición.
5. **Auditoría:** la reactivación automática se audita con el detalle de facturas pagadas y licencias reactivadas (Sección 14).

### 6.3. Ejemplo de trazabilidad temporal

| Momento | Hecho | Estado comercial | Licencias |
|---|---|---|---|
| T1 | Factura A vence impaga | `En mora` (1 vencida) | Accesos y licencias se mantienen (gracia) |
| T2 | Factura B vence impaga | `En mora` (2 vencidas) → suspensión inmediata | Todas `Suspended`; empresa `Suspended` |
| T3 | Se paga la factura A | 1 vencida restante → regularización | Empresa → `Active`; licencias con cobertura vigente → `Active`; la licencia de la factura B sigue `Suspended` hasta pago |
| T4 | Se paga la factura B | 0 vencidas; nueva cobertura pagada | La licencia de B se reactiva desde la fecha de confirmación de pago hasta el próximo aniversario (sin regalar el hueco T2–T4) |

---

## 7. Contratos públicos, Integration Events, endpoints REST y matriz de pruebas

### 7.1. Contrato público `IBillingApi`

```csharp
// Cmp.Modules.BillingDocuments.PublicApi/IBillingApi.cs
namespace Cmp.Modules.BillingDocuments.PublicApi;

/// <summary>Contrato público en memoria del módulo BillingDocuments (Doc 01, Sección 4.2).
/// Consultado por Dashboard, Subscriptions, Licenses y Companies. Solo lectura.</summary>
public interface IBillingApi
{
    Task<InvoiceSummaryDto?> GetByIdAsync(Guid invoiceId, CancellationToken ct = default);
    Task<IReadOnlyList<InvoiceSummaryDto>> GetByCompanyAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Estado comercial calculado (Sección 10.1). Consumido por Dashboard,
    /// Subscriptions (bloqueo de renovaciones), Licenses y Companies.</summary>
    Task<CommercialStatusDto> GetCommercialStatusAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Número de facturas vencidas e impagas (umbral de mora, Sección 10.2).</summary>
    Task<int> CountOverdueUnpaidInvoicesAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Indica si existe cobertura pagada (facturas Paid) para el intervalo dado.</summary>
    Task<bool> HasCoverageAsync(Guid subscriptionId, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default);
}

public sealed record InvoiceSummaryDto(
    Guid Id, Guid CompanyId, string ExternalDocumentRef,
    DateTimeOffset IssuedAt, DateTimeOffset DueAt, DateTimeOffset? PaidAt,
    string Status, IReadOnlyList<InvoiceItemDto> Items);

public sealed record InvoiceItemDto(
    Guid Id, Guid SubscriptionId, Guid ModuleId,
    DateTimeOffset CoverageStartAt, DateTimeOffset CoverageEndAt);

public sealed record CommercialStatusDto(
    Guid CompanyId, string Status, int OverdueUnpaidInvoices, int PendingNotDueInvoices);
```

Consumidores: `Dashboard` (indicadores de mora y estado comercial), `Subscriptions` (condición de renovación: empresa no `Suspended` por mora), `Licenses` (validación de cobertura ante anulación) y `Companies` (ejecución de suspensión/reactivación). El contrato es de **solo lectura**; los comandos viajan por endpoints REST y eventos.

### 7.2. Integration Events (Outbox, Sección 11.5)

Todos con JSON Schema versionado (Sección 11.4), sin PII (Sección 14), persistidos en el Outbox dentro de la transacción del comando. Estructura común: `eventId`, `eventType`, `occurredAt`, `companyId`, `productId`, `schemaVersion`, `correlationId`, `payload` (Sección 11.4).

| Evento | Disparador | Consumidores |
|---|---|---|
| `InvoiceRegistered` | Registro de factura externa (`Register`) | Subscriptions, Notifications, Audit |
| `InvoicePaid` | Confirmación de pago (`MarkAsPaid`, Sección 9.3) | Subscriptions/Licenses (activación, Doc 07 paso 4), motor de mora, Notifications, Audit |
| `InvoiceVoided` | Anulación sin hueco de cobertura | Subscriptions, Notifications, Audit |
| `InvoiceVoidedCoverageGap` | Anulación con hueco de cobertura detectado | Licenses (suspensión), Subscriptions, Notifications, Audit |
| `CompanyDelinquencyTriggered` | Empresa entra en `En mora` (transición) | Notifications, Audit |
| `CompanyDelinquencyResolved` | Empresa sale de `En mora` (regularización) | Notifications, Audit |
| `CompanyDelinquencyThresholdExceeded` | Umbral ≥ 2 facturas vencidas e impagas | Handler del `CMP Worker` → `SuspendCompanyForDelinquencyCommand` (Doc 03), Audit |
| `CompanyDelinquencyRegularized` | Regularización (< 2 vencidas tras pago) | Handler del `CMP Worker` → `ReactivateCompanyFromDelinquencyCommand` (Doc 03), Licenses, Audit |

**Traducción evento → comando (Sección 7.2):** `BillingDocuments` **publica** los Integration Events `CompanyDelinquencyThresholdExceeded` (≥ 2 facturas vencidas e impagas) y `CompanyDelinquencyRegularized` (< 2 vencidas tras regularización). El **handler del `CMP Worker`** consume esos eventos del Outbox y los traduce en la invocación de los comandos `SuspendCompanyForDelinquencyCommand` y `ReactivateCompanyFromDelinquencyCommand` definidos en el Documento 03 (Sección 4.2), cuyo handler en el módulo `Companies` ejecuta la transición de estado (`Active → Suspended` / `Suspended → Active`) y emite `CompanySuspended` / reactivación. La separación es deliberada: `BillingDocuments` decide la política de mora (cuándo se supera el umbral); `Companies` es el único ejecutor del cambio de estado de la empresa (Doc 03, Sección 4.2).

### 7.3. Endpoints REST

Expuestos mediante `MapBillingEndpoints` (`this IEndpointRouteBuilder`) (Doc 01, Sección 4.1). Todos validan aislamiento `CompanyId` (Doc 03, Sección 4.1) y auditan escrituras (Sección 14).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/invoices` | CMP Admin; Company Administrator (propias) | `200` | `403` |
| `GET` | `/api/v1/invoices/{id}` | CMP Admin; Company Administrator (propias) | `200` | `403`, `404` |
| `POST` | `/api/v1/invoices` | CMP Admin | `201` Pending | `400`, `403`, `409` (ref externa duplicada) |
| `POST` | `/api/v1/invoices/{id}/mark-as-paid` | CMP Admin (Sección 9.3) | `200` Paid | `403`, `404`, `409` (ya pagada) |
| `POST` | `/api/v1/invoices/{id}/void` | CMP Admin (Pending); **CMP Admin Full** (Paid, confirmación administrativa especial, Sección 9.4) | `200` Anulada | `400` (sin motivo), `403`, `404` |
| `POST` | `/api/v1/invoices/{id}/replace` | CMP Admin | `201` nueva factura enlazada | `400`, `403`, `404`, `409` |
| `GET` | `/api/v1/companies/{id}/commercial-status` | CMP Admin; Company Administrator (propia) | `200` estado comercial | `403`, `404` |

Notas:

- No existen endpoints de edición de facturas: la inmutabilidad (I-2) elimina `PUT`/`PATCH` sobre `/api/v1/invoices/{id}`.
- `POST /api/v1/invoices/{id}/void` sobre factura `Paid` exige `CMP Admin Full` con confirmación administrativa especial (step-up MFA, Doc 05); `CMP Admin Operational` recibe `403`.
- El estado comercial es de solo lectura: no existe endpoint de escritura.
- Los endpoints de empresa validan `CompanyId` del claim (404 anti-enumeración, Doc 03, Sección 5.1).

### 7.4. Matriz de pruebas

**Pruebas unitarias (dominio):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Registro de factura con campo monetario en el payload | Rechazado: el modelo no admite importes/monedas/impuestos (I-1, Sección 2.2) |
| U2 | Edición de factura registrada | Imposible: no existe operación de mutación (I-2, Sección 9.4) |
| U3 | Activación de licencia por registro de factura `Pending` | No ocurre: la factura sola nunca activa (I-3, Sección 9.2) |
| U4 | `MarkAsPaid` | `Paid` con `paid_at` efectiva; emite `InvoicePaid`; habilita activación |
| U5 | Anulación de factura `Paid` por `CMP Admin Operational` | `403` (solo `CMP Admin Full`, I-4, Sección 9.4) |
| U6 | Anulación de factura `Paid` por `CMP Admin Full` | Permitida con auditoría reforzada; sin reembolsos |
| U7 | Anulación con hueco: ítem `[01/01, 01/02)` sin otra cobertura | Hueco completo detectado; `InvoiceVoidedCoverageGap` + `LicenseSuspended` |
| U8 | Anulación con cobertura solapada total de otra factura `Paid` | Sin hueco; solo `InvoiceVoided` (solo `Paid` sustenta cobertura, Sección 4.1) |
| U9 | Anulación con cobertura parcial (solapa `[15/01, 15/02)` sobre `[01/01, 01/02)`) | Hueco detectado solo en `[01/01, 15/01)` |
| U10 | Períodos contiguos `[01/01, 01/02)` y `[01/02, 01/03)` | Sin hueco (semi-abierto `[a, b)`) |
| U10b | Ítem solapado cubierto solo por una factura `Pending` impaga | Hueco detectado: `Pending` no sustenta cobertura activa (Sección 4.1) |
| U11 | Hueco íntegramente en el pasado (`end <= now`) | No suspende licencias (sin reembolsos ni ajustes) |
| U12 | Motor: 1 factura vencida e impaga | `En mora`; sin suspensión; accesos y licencias se mantienen |
| U13 | Motor: 2 facturas vencidas e impagas | `En mora` + `SuspendCompanyForDelinquency` + suspensión global |
| U14 | Motor: 0 vencidas, 1 `Pending` no vencida | `Pendiente` |
| U15 | Motor: 0 `Pending`, licencias `Active` | `Al día` |
| U16 | Motor: 0 `Pending`, 0 licencias `Active` | `Sin actividad` |
| U17 | Jerarquía: empresa con factura vencida y también `Pending` no vencida | `En mora` (prioridad máxima) |
| U18 | `MarkAsPaid` idempotente sobre factura ya `Paid` | No re-emite `InvoicePaid` (I-7) |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Ciclo completo: registro → pago → activación | `InvoicePaid` en Outbox; `LicenseActivated` en Subscriptions/Licenses |
| I2 | Registro de factura por `Company Administrator` | `403` (solo CMP Admin) |
| I3 | Anulación de factura pagada con hueco de cobertura | `InvoiceVoidedCoverageGap` + `LicenseSuspended` inmediato; sin reembolsos; auditoría reforzada |
| I4 | Anulación de factura pagada sin hueco (otra factura válida cubre) | Solo `InvoiceVoided`; licencias intactas |
| I5 | Anulación de factura `Paid` por `CMP Admin Operational` | `403` (solo `CMP Admin Full`, Doc 05 I15) |
| I6 | Acumulación de 1 factura vencida | Estado `En mora`; accesos y licencias se mantienen durante la gracia |
| I7 | Acumulación de 2ª factura vencida | `CompanyDelinquencyThresholdExceeded` en Outbox; Worker invoca `SuspendCompanyForDelinquencyCommand`; empresa `Suspended`; todas las licencias `Suspended`; `LicenseSuspended` en Outbox |
| I8 | Pago que reduce de 2 a 1 vencidas | `CompanyDelinquencyRegularized` en Outbox; Worker invoca `ReactivateCompanyFromDelinquencyCommand`; empresa → `Active`; `CompanyDelinquencyResolved` |
| I9 | Reactivación con licencia de cobertura vigente | Licencia → `Active` hasta su `coverage_end_at` |
| I10 | Reactivación con licencia vencida | La licencia vencida **no** se reactiva; sin extensión gratuita |
| I11 | Reactivación idempotente (empresa ya `Active`) | No-op; sin evento duplicado |
| I12 | Job de mora idempotente | Re-ejecución no duplica suspensiones ni eventos |
| I13 | Usuario de empresa A consulta estado comercial de empresa B | `404` (aislamiento RLS) |
| I14 | `InvoiceRegistered`/`InvoicePaid`/`InvoiceVoided` en Outbox | Persistidos en la misma transacción del comando; entrega con reintentos/Dead Letter |
| I15 | Webhook de `CompanyDelinquencyTriggered` al producto satélite | Firma HMAC-SHA256 válida; idempotencia del consumidor (Sección 11.6) |
| I16 | `GET /api/v1/companies/{id}/commercial-status` por Company Administrator ajeno | `404` (anti-enumeración, Doc 03, Sección 5.1) |

**Criterios de aceptación generales:**

- Las pruebas de prohibición de campos monetarios (U1), inmutabilidad (U2), activación solo por pago (U3, I1), anulación de factura pagada con hueco (U7, I3), acumulación 1 vs. 2 facturas vencidas (U12–U13, I6–I7) y reactivación sin extensión gratuita (I9–I10) son **bloqueantes en CI/CD** (Sección 22.3).
- Ninguna transición a `Active` de licencias ocurre sin confirmación de pago (`MarkAsPaid`), verificado en todas las pruebas de activación.
- El motor de mora es idempotente y determinista respecto a la Zona Horaria Comercial Oficial.
- Ninguna prueba verifica importes, monedas, impuestos ni métodos de pago: su presencia es un defecto bloqueante (Sección 2.2).

---

## 8. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 2.2 Exclusiones (sin importes, monedas, impuestos, pagos) | Sección 3 (I-1); Sección 1 |
| 9.1 Registro de facturas externas y períodos de cobertura | Secciones 2.1, 2.2 |
| 9.2 Asociación de facturas; factura no activa licencias | Secciones 2.1, 3 (I-3) |
| 9.3 Registro de pago (solo CMP Admin) | Secciones 2.1 (`MarkAsPaid`), 7.3 |
| 9.4 Corrección y anulación; validación de cobertura | Secciones 2.3, 3 (I-2, I-4), 4 |
| 10.1 Estados comerciales y prioridad | Sección 5.1 |
| 10.2 Política de mora (1 vs. 2+ facturas vencidas) | Sección 5.2 |
| 10.3 Reactivación automática sin extensión gratuita | Sección 6 |
| 10.4 Distinción con baja `Deactivated` | Sección 5.2 (reglas complementarias) |
| 11.4/11.5 Eventos y Outbox transaccional | Sección 7.2 |
| 11.8 Push Revocation (`LicenseSuspended`) | Secciones 4.3, 5.2 |
| 23.5 UTC `timestamptz` + Zona Horaria Comercial Oficial | Secciones 3 (I-6), 5.3 |
| 25.3 Reglas detalladas de cálculo del estado comercial | Secciones 5.1–5.3 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 9 de la Sección 26 (API e integraciones), desarrollado en el Documento 09.

---

**Fin de la Especificación de Arquitectura N.º 08 — CMP v0.2.1**
