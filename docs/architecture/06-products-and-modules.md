# CMP — Productos y Módulos

**Especificación de Arquitectura N.º 06**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–05 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 6 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio (`Products` y `Modules`)
3. Ciclo de vida y política de retiro comercial
4. Declaración y aprobación de capacidades
5. Contratos, endpoints REST y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico de los dominios **Products** (`Cmp.Modules.Products`) y **Modules** (`Cmp.Modules.Modules`), conforme a las Secciones 2.2, 5, 11.3, 24.1 y 24.4 de la constitución v0.2.1 y a los Documentos 01–05 (Aprobados). Cubre:

- Modelo de dominio de productos y módulos con fronteras estrictas.
- Ciclo de vida y política de retiro comercial con derechos adquiridos.
- Declaración y aprobación de capacidades.
- Contratos públicos, endpoints REST y matriz de pruebas.

Este documento **no** define: suscripciones y licencias (Doc del módulo Subscriptions/Licenses), credenciales M2M (Doc del módulo Integrations) ni la infraestructura de despliegue de productos.

---

## 2. Modelo de dominio (`Cmp.Modules.Products` y `Cmp.Modules.Modules`)

### 2.1. Agregado `Product`

```csharp
// Cmp.Modules.Products.Domain/Product.cs
public sealed class Product : AggregateRoot
{
    public ProductId Id { get; private set; }                 // UUID v7 inmutable (Sección 24.1)
    public ProductCode Code { get; private set; }             // único en plataforma, inmutable
    public ProductName Name { get; private set; }
    public CommercialStatus Status { get; private set; }      // Active | Retired (Sección 5.3)
    public IReadOnlyCollection<DeclaredCapability> DeclaredCapabilities => _capabilities;

    public static Product Register(ProductCode code, ProductName name) { /* ... */ }
    public void DeclareCapability(DeclaredCapability capability) { /* ... */ }
    public void RetireCommercially(string reason) { /* ... */ }   // Sección 5.3
}
```

### 2.2. Agregado `Module`

```csharp
// Cmp.Modules.Modules.Domain/Module.cs
public sealed class Module : AggregateRoot
{
    public ModuleId Id { get; private set; }                  // UUID v7 inmutable (Sección 24.1)
    public ProductId ProductId { get; private set; }          // FK interna → cmp_products
    public ModuleCode Code { get; private set; }              // único por producto, inmutable
    public ModuleName Name { get; private set; }
    public CommercialStatus Status { get; private set; }      // Active | Retired
    public IReadOnlyCollection<DeclaredCapability> DeclaredCapabilities => _capabilities;
    public ModuleQuotaParameters? Quota { get; private set; } // p. ej. límite de usuarios (Sección 7.2)

    public static Module Register(ProductId productId, ModuleCode code, ModuleName name) { /* ... */ }
    public void RetireCommercially(string reason) { /* ... */ }
}

// Parámetros de cupo (si el módulo lo define, p. ej. límite de usuarios, Sección 7.2)
public sealed record ModuleQuotaParameters(
    QuotaType Type,        // UserCount | Custom
    int DefaultLimit);
```

**Naturaleza de `Module.ProductId` (regla R8 del Doc 02):** es una **referencia lógica por UUID v7** entre los esquemas `cmp_modules` y `cmp_products`, **sin FK física cruzada entre esquemas distintos**. La coherencia referencial se valida en la aplicación: al registrar el módulo, el handler consulta `IProductsApi.GetByIdAsync(productId)` y rechaza el registro si el producto no existe o está `Retired`. Dentro del esquema `cmp_modules` sí rigen FKs estrictas (Doc 02, Sección 3.3).

Invariantes:

1. `ProductId` y `ModuleId` son UUID v7 **inmutables** (Sección 24.1): nunca se reciclan ni se reutilizan.
2. `ProductCode` es único en plataforma; `ModuleCode` es único dentro de su producto. La combinación `(product_code, module_code)` es globalmente única.
3. Un `Module` siempre pertenece a un `Product` mediante la referencia lógica descrita arriba (sin FK física cruzada entre esquemas, regla R8 del Doc 02).
4. Las capacidades declaradas siguen el formato canónico `<product_code>.<module_code>.<action>` (Doc 05, Sección 2.1, invariante 5).
5. Un `Product` `Retired` no admite nuevos módulos ni cambios de capacidades.

### 2.3. Fronteras estrictas del dominio (Secciones 2.2, 5.2 y 24.4)

CMP es una plataforma de **administración comercial, identidad y licenciamiento**. Los dominios Products y Modules **prohíben estrictamente** gestionar:

| Prohibido | Justificación normativa |
|---|---|
| Versiones técnicas de software de los productos | Sección 24.4: CMP no gestiona versiones técnicas ni despliegues |
| Matrices de compatibilidad entre versiones | Fuera del alcance comercial de CMP |
| Servidores, instalaciones o endpoints de infraestructura | Sección 24.4: la infraestructura técnica es responsabilidad de cada producto |
| Configuración operativa interna de los productos | CMP solo administra lo comercial (Sección 2.2) |

Lo que CMP **sí** administra: catálogo comercial (productos y módulos), capacidades declaradas y aprobadas, estado comercial (`Active`/`Retired`), y los parámetros de cupo que condicionan licencias y límites (p. ej. límite de usuarios, Sección 7.2).

---

## 3. Ciclo de vida y política de retiro comercial (Sección 5.3)

### 3.1. Máquina de estados

```mermaid
stateDiagram-v2
    [*] --> Active : RegisterProduct / RegisterModule
    Active --> Retired : RetireCommercially (motivo obligatorio)
    Retired --> [*]
    note right of Retired
        Estado terminal comercial.
        No existe transición de regreso a Active:
        un relanzamiento crea un nuevo Product/Module.
    end note
```

La transición es irreversible: un producto o módulo retirado no se reactiva; si vuelve a comercializarse, se registra una nueva entrada de catálogo (Sección 5.3).

### 3.2. Reglas exactas al retirar comercialmente

Al ejecutar `RetireCommercially` sobre un producto o módulo:

1. **Bloqueo inmediato de nuevas contrataciones y solicitudes:** no se aceptan nuevas suscripciones ni `ModuleRequests` sobre el producto/módulo retirado (Sección 8.5).
2. **Bloqueo de renovaciones futuras:** el generador automático de renovaciones (Sección 8.3) deja de emitir facturas para períodos que inicien después del retiro; las renovaciones ya generadas y pendientes se marcan `Cancelled`.
3. **Respeto de derechos adquiridos:** las licencias pagadas existentes permanecen `Active` hasta su `coverage_end_at` natural, sin apagado abrupto. Los usuarios de las empresas afectadas conservan el servicio por el período ya pagado.
4. **No apaga infraestructura externa:** el retiro comercial en CMP es un acto de catálogo y licenciamiento; **no** apaga ni despliega nada en la infraestructura del producto. La coordinación operativa del apagado técnico (si procede) es responsabilidad del producto, fuera de CMP (Sección 24.4).

Reglas complementarias:

- El retiro exige motivo y es auditado (Sección 14).
- Un módulo no puede retirarse si su producto ya está `Retired` (el retiro del producto retira lógicamente todo su catálogo).
- Las suscripciones `PendingPayment` de un módulo retirado se cancelan automáticamente.

### 3.3. Evento `ProductModuleChanged` (Sección 11.4)

Toda transición de catálogo emite `ProductModuleChanged` vía Transactional Outbox (Sección 11.5):

| Campo | Contenido |
|---|---|
| `entity_type` | `Product` \| `Module` |
| `product_id` / `module_id` | Identificadores UUID v7 |
| `change_type` | `Registered` \| `Retired` \| `CapabilitiesChanged` |
| `occurred_at` | UTC (Sección 23.5) |
| `correlation_id` | Correlación de la operación |

Consumidores: `Subscriptions` (bloqueo de renovaciones), `Licenses` (estado de licencias), `Integrations` (capacidades M2M), `Notifications` y productos satélite vía webhooks HMAC (Sección 11.6).

---

## 4. Declaración y aprobación de capacidades (Sección 11.3)

### 4.1. Flujo de declaración y aprobación

```mermaid
sequenceDiagram
    participant PR as Producto satélite
    participant API as CMP API (Products)
    participant ADM as CMP Admin Full
    participant OUT as Outbox
    participant AU as Authorization / Integrations

    PR->>API: Declara capacidades (<product_code>.<module_code>.<action>)
    API->>API: Persiste declaración (estado PendingApproval)
    API-->>PR: 202 Declaración registrada
    ADM->>API: Revisa declaración
    alt Aprobación
        API->>API: Marca capacidades como Approved
        API->>OUT: ProductModuleChanged (CapabilitiesChanged)
        API->>AU: Capacidades disponibles como techo de permisos y alcance M2M
    else Rechazo
        API-->>PR: Motivo del rechazo; capacidades no activas
    end
```

Reglas del flujo:

1. **Declaración:** el producto declara sus capacidades mediante el formato canónico `<product_code>.<module_code>.<action>` (Doc 05, invariante 5). La declaración es una propuesta; no otorga derechos hasta su aprobación.
2. **Revisión:** solo `CMP Admin Full` revisa, aprueba o rechaza capacidades (Sección 6.7). Cada decisión se audita con motivo.
3. **Efecto de la aprobación:** las capacidades aprobadas alimentan (a) el **techo de permisos** en `Authorization` (Doc 05, Sección 2.2: `CapacidadesContratadasActivas`) y (b) el **alcance permitido** de las credenciales M2M en `Integrations` (`approved_capabilities`, Doc 02, Sección 3.9ter).

**Persistencia del ciclo de aprobación:** cada capacidad declarada mantiene su **estado** (`PendingApproval` | `Approved` | `Rejected`), el **actor** (`CMP Admin Full` que decidió) y la **fecha de decisión** (UTC, Sección 23.5), junto con el motivo en caso de rechazo. Al aprobarse, la capacidad habilita su registro en `product_capability_approvals` del esquema `cmp_integrations` (Doc 02, Sección 3.9ter), que es la tabla consultada por `Authorization` (techo de permisos) e `Integrations` (alcance M2M).

### 4.2. Compatibilidad de cambios de capacidades

| Tipo de cambio | Ejemplos | Tratamiento |
|---|---|---|
| **Compatible** | Agregar capacidades nuevas opcionales; ampliar descripción/metadatos sin alterar semántica | Se aplica tras aprobación ordinaria; no invalida contratos existentes ni credenciales M2M vigentes |
| **Incompatible** | Modificar la semántica de una capacidad existente, eliminar una capacidad, cambiar el formato de una clave | Exige **nueva aprobación** de `CMP Admin Full` y, si afecta contratos de integración, **nueva versión de contrato** (Sección 11.1); las credenciales M2M existentes deben re-aprobarse antes de usar las nuevas capacidades |

Regla de compatibilidad: un cambio es compatible solo si **ningún consumidor existente pierde capacidades** que ya usa. Ante duda, se trata como incompatible y exige nueva aprobación.

### 4.3. Alimentación del techo de permisos y del alcance M2M

- **Authorization (Doc 05):** las capacidades aprobadas y activas de los productos contratados por la empresa constituyen `CapacidadesContratadasActivas` en el algoritmo de permisos efectivos (Sección 2.2 del Doc 05). Ningún rol ni override puede excederlas.
- **Integrations (credenciales M2M):** el alcance de una credencial M2M (`approved_capabilities`, Doc 02, Sección 3.9ter) es un subconjunto de las capacidades aprobadas del producto; una credencial nunca puede operar una capacidad no aprobada (Sección 11.3).
- Un cambio incompatible de capacidades puede requerir nueva versión de contrato de integración (Sección 11.1) y nueva aprobación de credenciales M2M.

---

## 5. Contratos, endpoints REST y matriz de pruebas

### 5.1. Contratos públicos de solo lectura

```csharp
// Cmp.Modules.Products.PublicApi/IProductsApi.cs
namespace Cmp.Modules.Products.PublicApi;

/// <summary>Contrato público en memoria del módulo Products (Doc 01, Sección 4.2).</summary>
public interface IProductsApi
{
    Task<ProductSummaryDto?> GetByIdAsync(Guid productId, CancellationToken ct = default);
    Task<ProductSummaryDto?> GetByCodeAsync(string productCode, CancellationToken ct = default);
    Task<IReadOnlyList<ProductSummaryDto>> GetActiveAsync(CancellationToken ct = default);
    Task<IReadOnlySet<string>> GetApprovedCapabilitiesAsync(Guid productId, CancellationToken ct = default);
}

public sealed record ProductSummaryDto(Guid Id, string Code, string Name, string Status);

// Cmp.Modules.Modules.PublicApi/IModulesApi.cs
public interface IModulesApi
{
    Task<ModuleSummaryDto?> GetByIdAsync(Guid moduleId, CancellationToken ct = default);
    Task<IReadOnlyList<ModuleSummaryDto>> GetByProductAsync(Guid productId, CancellationToken ct = default);
    Task<ModuleQuotaDto?> GetQuotaAsync(Guid moduleId, CancellationToken ct = default);
    Task<bool> IsCommerciallyActiveAsync(Guid moduleId, CancellationToken ct = default);
}

public sealed record ModuleSummaryDto(Guid Id, Guid ProductId, string Code, string Name, string Status);
```

Consumidores: `Subscriptions` (validar que el módulo esté comercialmente activo antes de suscribir/renovar), `Licenses` (catálogo al emitir licencias), `Authorization` (capacidades como techo de permisos) e `Integrations` (alcance M2M). Ambos contratos son de **solo lectura**: la mutación del catálogo es exclusiva de estos módulos.

### 5.2. Endpoints REST

Los endpoints se exponen mediante `MapProductsEndpoints` y `MapModulesEndpoints` (`this IEndpointRouteBuilder`) en las capas de infraestructura de cada módulo (Doc 01, Sección 4.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/products` | CMP Admin; Company Administrator (catálogo visible) | `200` catálogo activo | `403` |
| `GET` | `/api/v1/products/{id}` | CMP Admin; Company Administrator | `200` | `404` |
| `POST` | `/api/v1/products` | CMP Admin Full | `201` | `400`, `409` (código duplicado), `403` |
| `POST` | `/api/v1/products/{id}/retire` | CMP Admin Full | `200` | `400` (ya retirado), `403`, `404` |
| `GET` | `/api/v1/modules` | CMP Admin; Company Administrator (módulos de productos contratados) | `200` | `403` |
| `POST` | `/api/v1/modules` | CMP Admin Full | `201` | `400`, `409`, `403` |
| `POST` | `/api/v1/modules/{id}/retire` | CMP Admin Full | `200` | `400`, `403`, `404` |
| `POST` | `/api/v1/products/{id}/capabilities` | Producto satélite (M2M) | `202` declaración registrada | `400`, `401` |
| `POST` | `/api/v1/products/{id}/capabilities/approve` | CMP Admin Full | `200` capacidades aprobadas | `403` (solo Full), `404` |

Notas:

- El catálogo es **global** (no multi-tenant): los endpoints de lectura no filtran por `CompanyId`, pero los de escritura exigen rol administrativo de plataforma (Doc 02, Sección 3.3).
- `Company Administrator` solo ve productos/módulos con estado comercial relevante para su empresa; no administra el catálogo global.
- Toda operación de escritura se audita (Sección 14).

### 5.3. Matriz de pruebas

**Pruebas unitarias (dominio):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | `Register` con código válido | `Product` Active, `ProductModuleChanged (Registered)` |
| U2 | `ProductCode` duplicado | Rechazo por unicidad global |
| U3 | `Module` con `ProductCode` de otro producto en la clave de capacidad | Rechazo: formato canónico `<product_code>.<module_code>.<action>` |
| U4 | `RetireCommercially` sin motivo | `ValidationException` |
| U5 | `RetireCommercially` sobre producto ya `Retired` | `InvalidOperationException` (irreversibilidad) |
| U6 | Nuevo módulo sobre producto `Retired` | `InvalidOperationException` |
| U7 | Retiro de módulo con licencias activas | Licencias permanecen `Active` hasta `coverage_end_at` |
| U8 | Retiro de módulo con suscripción `PendingPayment` | Suscripción cancelada automáticamente |
| U9 | Declaración de capacidad con formato inválido | Rechazo de la clave (formato canónico) |
| U10 | Cambio incompatible sin nueva aprobación | Rechazado |

**Pruebas de integración (Testcontainers, PostgreSQL real):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Retiro de módulo con licencias vigentes | Licencias `Active` hasta `coverage_end_at`; sin apagado |
| I2 | Nueva contratación sobre módulo `Retired` | Rechazada (bloqueo de contrataciones) |
| I3 | `ModuleRequest` sobre módulo `Retired` | Rechazada (Sección 8.5) |
| I4 | Generador de renovaciones tras retiro | No emite facturas para períodos posteriores al retiro |
| I5 | Renovación ya generada y pendiente al retiro | Marcada `Cancelled` |
| I6 | `ProductModuleChanged` en Outbox tras retiro | Evento persistido en la misma transacción |
| I7 | Producto declara capacidad y CMP Admin Full aprueba | Capacidad activa; visible para Authorization e Integrations |
| I8 | Producto declara capacidad con clave de otro producto | Rechazada (formato canónico) |
| I9 | Credencial M2M intenta capacidad no aprobada | Rechazada (alcance M2M) |
| I10 | Cambio incompatible de capacidad | Exige nueva aprobación; credenciales M2M re-aprobadas |
| I11 | Usuario de empresa consulta catálogo | Solo ve productos/módulos `Active` (catálogo global, sin datos de otras empresas) |
| I12 | CMP Admin Operational intenta aprobar capacidades | `403` (solo CMP Admin Full) |
| I13 | Aislamiento: catálogo global legible por cualquier usuario autenticado | `200` sin filtrar por empresa (tabla global, Doc 02, Sección 3.10) |
| I14 | Retiro de producto con módulos activos | Todo el catálogo del producto queda `Retired` lógicamente |
| I15 | Re-registro de producto retirado con mismo código | `409` (códigos inmutables y únicos; el relanzamiento es una nueva entrada) |

**Criterios de aceptación generales:**

- Las pruebas de retiro con derechos adquiridos (U7, I1–I2) y de unicidad de códigos (U2, I15) son bloqueantes en CI/CD (Sección 22.3).
- Ningún endpoint expone gestión de versiones técnicas, infraestructura o compatibilidad (verificado en pruebas de contrato).
- Todo cambio de catálogo genera auditoría + `ProductModuleChanged` (idempotencia verificada).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 2.2 CMP administra comercial, identidad y licenciamiento | Sección 2.2 (fronteras) |
| 5.1/5.2 Productos y módulos como catálogo comercial | Sección 2 |
| 5.3 Retiro comercial con derechos adquiridos | Sección 3.2 |
| 7.2 Parámetros de cupo (límite de usuarios) | Sección 2.2 (`ModuleQuotaParameters`) |
| 8.3 Bloqueo de renovaciones al retirar | Sección 3.2 (regla 2) |
| 8.5 Solicitudes de módulos bloqueadas al retirar | Sección 3.2 (regla 1) |
| 11.3 Capacidades declaradas y aprobadas; alcance M2M | Sección 4 |
| 11.4 Eventos con JSON Schema (`ProductModuleChanged`) | Sección 3.3 |
| 11.5 Outbox transaccional | Sección 3.3 |
| 24.1 UUID v7 inmutables | Sección 2.1 (invariante 1) |
| 24.4 CMP no gestiona versiones técnicas ni infraestructura | Sección 2.2 |
| 6.7 Solo CMP Admin Full aprueba capacidades | Sección 4.1 |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 7 de la Sección 26 (Subscriptions y Licenses).

---

**Fin de la Especificación de Arquitectura N.º 06 — CMP v0.2.1**
