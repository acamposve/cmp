# CMP — Companies y Aislamiento Multi-Tenant

**Especificación de Arquitectura N.º 03**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado), `docs/architecture/01-general-architecture-and-monorepo.md` (Aprobado) y `docs/architecture/02-data-model-and-relationships.md` (Aprobado)
**Estado:** Aprobado
**Alcance:** Punto 3 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio (`Cmp.Modules.Companies.Domain`)
3. Casos de uso y contratos (`Application` y `PublicApi`)
4. Arquitectura de aislamiento de extremo a extremo (defensa en profundidad)
5. Endpoints REST (`/api/v1/companies`) y criterios de aceptación
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico del dominio **Companies** y la arquitectura de aislamiento multi-tenant de extremo a extremo, conforme a la constitución v0.2.1 y a los Documentos 01 y 02 (Aprobados). Cubre:

- Modelo de dominio: entidad `Company`, value objects y máquina de estados.
- Casos de uso, contratos públicos e Integration Events.
- Aislamiento de defensa en profundidad desde la petición HTTP hasta RLS.
- Endpoints REST y matriz de criterios de aceptación/pruebas.

Este documento **no** define: el modelo de datos físico (Doc 02, Aprobado), los contratos OpenAPI detallados por endpoint (Doc 04) ni la lógica de mora (Doc del módulo Subscriptions/BillingDocuments).

---

## 2. Modelo de dominio (`Cmp.Modules.Companies.Domain`)

### 2.1. Entidad `Company`

```csharp
// Cmp.Modules.Companies.Domain/Company.cs
public sealed class Company : AggregateRoot
{
    public CompanyId Id { get; private set; }                 // UUID v7 (Sección 24.1)
    public TaxIdentification TaxIdentification { get; private set; }
    public string LegalName { get; private set; }
    public string TradeName { get; private set; }
    public CountryCode Country { get; private set; }
    public InternationalAddress Address { get; private set; }
    public PhoneE164 Phone { get; private set; }
    public EmailAddress ContactEmail { get; private set; }
    public CompanyStatus Status { get; private set; }
    public DateTimeOffset RegisteredAt { get; private set; }
    public DateTimeOffset? SuspendedAt { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }

    // Fábrica: única vía de creación (Sección 4.1).
    public static Company Register(
        TaxIdentification taxIdentification,
        string legalName, string tradeName,
        CountryCode country, InternationalAddress address,
        PhoneE164 phone, EmailAddress contactEmail) { /* ... */ }

    // Transiciones (ver máquina de estados, Sección 1.2).
    public void SuspendForDelinquency(string reason, Guid correlationId) { /* ... */ }
    public void ReactivateFromDelinquency() { /* ... */ }
    public void Deactivate(string reason) { /* ... */ }
    public void AdministrativelyReactivate(string reason) { /* ... */ }
}
```

Invariantes de la entidad:

1. `TaxIdentification` es único en la plataforma. La **validación de formato y normalización** ocurre en el Value Object (dominio); la **unicidad global en plataforma** se valida en `RegisterCompanyCommandHandler` (Application, consulta previa) y se garantiza definitivamente con el índice único `ux_companies_tax_identification` en PostgreSQL (Doc 02, Sección 3.1) como última línea de defensa ante condiciones de carrera.
2. Toda transición de estado genera un Integration Event y un registro de auditoría (Secciones 7 y 14 de la constitución).
3. Una empresa `Deactivated` no puede transicionar a `Suspended` ni recibir operaciones comerciales.
4. Los datos de perfil solo son modificables en estado `Active` o `Suspended` (no en `Deactivated`).

### 2.2. Máquina de estados

```mermaid
stateDiagram-v2
    [*] --> Active : RegisterCompany
    Active --> Suspended : SuspendCompanyForDelinquency (2+ facturas vencidas, Sección 10.2)
    Suspended --> Active : ReactivateFromDelinquency (automática, Sección 10.3)
    Active --> Deactivated : DeactivateCompany (baja administrativa, Sección 10.4)
    Suspended --> Deactivated : DeactivateCompany
    Deactivated --> Active : AdministrativelyReactivate (excepcional, auditada)
    Deactivated --> [*]
    note right of Suspended : Reactivación automática al regularizar deuda (Sección 10.3)
    note right of Deactivated : Sin reactivación automática; solo administrativa excepcional
```

Transiciones permitidas:

| Desde | Hacia | Disparador | Norma |
|---|---|---|---|
| — | `Active` | `RegisterCompany` | Sección 4.1 |
| `Active` | `Suspended` | 2+ facturas vencidas e impagas (mora) | Sección 10.2 |
| `Suspended` | `Active` | Regularización de la deuda (automática) | Sección 10.3 |
| `Active`/`Suspended` | `Deactivated` | Baja lógica administrativa (CMP Admin) | Sección 10.4 |
| `Deactivated` | `Active` | Reactivación administrativa excepcional, auditada | Sección 10.4 |

Invariantes de transición:

- `Suspended` y `Deactivated` exigen motivo (`reason`) no vacío y quedan auditados.
- `Deactivated` es terminal salvo reactivación administrativa excepcional.
- Ninguna transición elimina datos: la baja es siempre lógica (Sección 10.4).

### 2.3. Value Objects

| Value Object | Validación | Norma |
|---|---|---|
| `TaxIdentification` | No vacío, formato y normalización (sin espacios/guiones). La unicidad global **no** se valida aquí: se valida en `RegisterCompanyCommandHandler` + índice único en PostgreSQL | Sección 4.1 |
| `CountryCode` | ISO 3166-1 alpha-2 (2 letras mayúsculas) | Sección 4.1 |
| `InternationalAddress` | Formato internacional completo | Sección 4.1 |
| `PhoneE164` | Formato E.164 con código de país (`+` y 8–15 dígitos) | Sección 4.1 |
| `EmailAddress` | RFC 5322, normalización en minúsculas | Sección 4.1 |

### 2.4. Suspensión comercial vs. baja administrativa

| Aspecto | `Suspended` (mora) | `Deactivated` (baja lógica) |
|---|---|---|
| Naturaleza | Estado comercial transitorio | Baja lógica administrativa |
| Causa | 2+ facturas vencidas e impagas (Sección 10.2) | Decisión administrativa (Sección 10.4) |
| Efecto | Bloqueo de accesos y suspensión de todas las licencias | Baja lógica: sin operaciones comerciales; datos conservados |
| Reactivación | **Automática** al regularizar la deuda (Sección 10.3) | **Nunca automática**: solo administrativa excepcional, con autorización especial y auditoría |
| Justificación | La mora es reversible por pago; el estado comercial debe reflejar la realidad de la deuda sin intervención manual | La baja implica cese de relación comercial; reactivarla automáticamente sería incorrecto jurídicamente y operativamente |

Esta distinción es la razón por la que `ReactivateFromDelinquency` es automático y `AdministrativelyReactivate` es una operación excepcional separada, con auditoría reforzada.



---

## 3. Casos de uso y contratos (`Application` y `PublicApi`)

### 3.1. Comandos y consultas (`Cmp.Modules.Companies.Application`)

| Caso de uso | Tipo | Actor | Descripción |
|---|---|---|---|
| `RegisterCompanyCommand` | Comando | CMP Admin | Registra una nueva empresa en estado `Active`. Valida unicidad de `TaxIdentification`. Emite `CompanyCreated`. |
| `UpdateCompanyProfileCommand` | Comando | CMP Admin, Company Administrator (propia empresa) | Actualiza datos de perfil (nombre, dirección, teléfono, email de contacto). Prohibido en `Deactivated`. |
| `SuspendCompanyForDelinquencyCommand` | Comando | Sistema (Worker, política de mora) | Transiciona a `Suspended` por 2+ facturas vencidas. Genera `CompanySuspended`. |
| `ReactivateCompanyFromDelinquencyCommand` | Comando | Sistema (Worker, al regularizar deuda) | Transición automática `Suspended → Active`. Genera `CompanyReactivated`. |
| `DeactivateCompanyCommand` | Comando | CMP Admin (autorización especial) | Baja lógica administrativa. Genera `CompanyDeactivated`. |
| `AdministrativelyReactivateCompanyCommand` | Comando | CMP Admin con permiso de acceso completo | Reactivación excepcional `Deactivated → Active`, con motivo obligatorio y auditoría reforzada. |
| `GetCompanyByIdQuery` | Consulta | CMP Admin; Company Administrator (propia empresa) | Obtiene una empresa por Id. |
| `ListCompaniesQuery` | Consulta | CMP Admin | Lista paginada con filtros por estado y texto. |

Reglas transversales de los casos de uso:

- Todo comando genera registro de auditoría vía `IAuditRecorder` (Doc 01, Sección 4.4) y, cuando corresponde, evento en el Outbox vía `IOutboxWriter`.
- Los comandos de transición de estado son idempotentes: re-aplicar la misma transición no duplica eventos.
- `SuspendCompanyForDelinquencyCommand` y `ReactivateFromDelinquencyCommand` solo son invocables por el Worker (política de mora), nunca por endpoints HTTP.

### 3.2. Contrato público `ICompaniesApi`

```csharp
// Cmp.Modules.Companies.PublicApi/ICompaniesApi.cs
namespace Cmp.Modules.Companies.PublicApi;

/// <summary>Contrato público en memoria del módulo Companies (Doc 01, Sección 4.2).</summary>
public interface ICompaniesApi
{
    Task<CompanySummaryDto?> GetByIdAsync(Guid companyId, CancellationToken ct = default);
    Task<CompanyStatusDto> GetStatusAsync(Guid companyId, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid companyId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanySummaryDto>> GetByIdsAsync(
        IEnumerable<Guid> companyIds, CancellationToken ct = default);
}

public sealed record CompanySummaryDto(
    Guid Id, string LegalName, string TradeName, string Status);

public sealed record CompanyStatusDto(Guid Id, string Status);
```

Reglas del contrato:

- Solo lectura: otros módulos consultan estado, nunca mutan `Company` (la mutación es exclusiva de este módulo).
- No expone entidades de dominio ni tipos de `Infrastructure` (Doc 01, Sección 4.5).
- Los consumidores típicos son `Subscriptions` (validar estado antes de renovar), `Licenses` (suspensión de licencias) y `Notifications` (destinatarios de avisos).

### 3.3. Integration Events

| Evento | Disparador | Consumidores típicos |
|---|---|---|
| `CompanyCreated` | `RegisterCompanyCommand` | Notifications (bienvenida), Audit |
| `CompanySuspended` | `SuspendCompanyForDelinquencyCommand` | Licenses (suspender licencias), Notifications (aviso obligatorio, Sección 15.1), Products vía webhooks |
| `CompanyReactivated` | `ReactivateFromDelinquencyCommand` | Licenses (reactivar licencias), Notifications |
| `CompanyDeactivated` | `DeactivateCompanyCommand` | Licenses (revocar), Identity (revocar sesiones), Products vía webhooks |

Todos los eventos se persisten en el Transactional Outbox dentro de la transacción del comando (Sección 11.5) y se distribuyen como webhooks HMAC a los productos satélite (Sección 11.6).

---

## 4. Arquitectura de aislamiento de extremo a extremo (defensa en profundidad)

### 4.1. Flujo completo de una petición multi-tenant

```mermaid
sequenceDiagram
    participant FE as Frontend (React)
    participant MW as Pipeline .NET 10
    participant TCA as ITenantContextAccessor
    participant EF as EF Core (repositorio)
    participant INT as TenantSessionInterceptor
    participant PG as PostgreSQL (RLS)

    FE->>MW: GET /api/v1/companies/{id} (JWT contextual)
    MW->>MW: 1. Valida firma/issuer/audience/expiración
    MW->>MW: 2. Extrae claim company_id del JWT (NUNCA de headers, ruta o body)
    MW->>TCA: 3. ITenantContextAccessor.Current = {CompanyId, Role, IsPlatformAdmin}
    MW->>INT: 4. TransactionStarted → set_config('app.current_company_id', @id, true)
    MW->>EF: 5. Consulta con filtro obligatorio CompanyId (capa 1)
    EF->>PG: 6. SQL dentro de transacción con contexto fijado
    PG->>PG: 7. RLS: USING (company_id = NULLIF(current_setting(...))::uuid) (capa 2)
    PG-->>EF: Solo filas de la empresa del contexto
    EF-->>MW: Resultado
    MW-->>FE: 200 OK
```

Capas de defensa (en orden de ejecución):

| Capa | Mecanismo | Si falla la capa anterior |
|---|---|---|
| 1. Autenticación | Validación de firma, issuer, audience y expiración del JWT contextual (5–15 min) | Request rechazada (401) |
| 2. Extracción del contexto | `ITenantContextAccessor` lee **exclusivamente** el claim `company_id` del JWT. **Prohibido** confiar en headers, parámetros de ruta o body enviados por el frontend (Sección 4.2 de la constitución) | Sin contexto → RLS bloquea todo (fail-closed) |
| 3. Interceptor transaccional | `TenantSessionInterceptor` (Doc 01, Sección 5.4): `set_config(..., is_local => true)` dentro de la transacción | El contexto muere con la transacción; sin fuga entre requests |
| 4. Repositorios EF Core | Todo query incluye filtro explícito por `CompanyId` (global query filter) | RLS sigue protegiendo |
| 5. PostgreSQL RLS | `ENABLE` + `FORCE` + política `NULLIF(current_setting('app.current_company_id', true), '')::uuid` | Última línea de defensa ante bugs de aplicación |

Regla normativa: el backend **nunca** acepta `CompanyId` desde el frontend como dato de confianza; el claim del JWT contextual es la única fuente (Sección 4.2). Un `CompanyId` en ruta/body solo se usa para **verificar coincidencia** con el claim, jamás para autorizar.

### 4.2. Operaciones administrativas globales (CMP Admin)

Las operaciones globales de CMP Admin (p. ej. `ListCompaniesQuery`, auditoría global) requieren atravesar el RLS de forma controlada:

1. El pipeline valida el rol `CMP Admin` y el permiso específico (`IPermissionEvaluator`, Deny-overrides, Sección 7.5).
2. `ITenantContextAccessor` marca `IsPlatformAdmin = true` solo si el JWT contiene el claim de administrador de plataforma **y** el endpoint está en la lista blanca de operaciones globales.
3. `TenantSessionInterceptor` ejecuta `SELECT set_config('app.bypass_rls', 'on', true)` dentro de la transacción.
4. **Auditoría obligatoria:** cada transacción con bypass genera registro de auditoría con actor, endpoint, motivo y `correlation_id` (Sección 14). Un bypass sin registro de auditoría asociado hace fallar la prueba de integración (Doc 01, Sección 5.8).
5. El bypass se aplica por transacción (`is_local => true`): nunca persiste más allá del commit/rollback.

### 4.3. Contexto en el CMP Worker

El Worker no recibe JWT: su contexto se fija por unidad de trabajo:

1. Al consumir un mensaje del Outbox, el Worker lee el `company_id` del payload del evento (persistido por el módulo emisor dentro de su propia transacción RLS).
2. `ITenantContextAccessor` se fija con ese `CompanyId` para la unidad de trabajo completa (todos los repositorios de esa ejecución).
3. Las operaciones verdaderamente globales del Worker (p. ej. escaneo de mora multi-empresa) usan `app.bypass_rls = 'on'` con registro de auditoría por lote, o iteran empresa por empresa fijando el contexto por unidad de trabajo (preferido).
4. Al finalizar la unidad de trabajo, el contexto se descarta; el siguiente mensaje fija el suyo.

### 4.4. Resumen de defensa en profundidad

```mermaid
flowchart LR
    A["JWT contextual<br/>(claim company_id)"] --> B["ITenantContextAccessor<br/>(fuente única de verdad)"]
    B --> C["TenantSessionInterceptor<br/>set_config is_local=true"]
    C --> D["EF Core: global query filter<br/>CompanyId (capa 1)"]
    D --> E["PostgreSQL RLS<br/>FORCE ROW LEVEL SECURITY (capa 2)"]
    E --> F["Auditoría de todo acceso<br/>incluido bypass (Sección 14)"]
```

Ninguna capa es opcional: la eliminación de cualquiera de ellas invalida la aprobación de este documento. Las pruebas de la Sección 5.2 verifican cada capa de forma independiente.

---

## 5. Endpoints REST (`/api/v1/companies`) y criterios de aceptación

### 5.1. Endpoints

Los endpoints se exponen mediante `MapCompaniesEndpoints(this IEndpointRouteBuilder app)` en `Cmp.Modules.Companies.Infrastructure` (Doc 01, Sección 4.1).

| Método | Ruta | Actor autorizado | Éxito | Errores |
|---|---|---|---|---|
| `POST` | `/api/v1/companies` | CMP Admin (permiso `companies.create`) | `201 Created` + `Location` | `400` validación, `409` TaxIdentification duplicada, `403` |
| `GET` | `/api/v1/companies/{id}` | CMP Admin; Company Administrator (solo `id` = claim `company_id`) | `200 OK` | `404` (no existe o no visible), `403` |
| `PUT` | `/api/v1/companies/{id}` | CMP Admin; Company Administrator (propia empresa, estado `Active`/`Suspended`) | `200 OK` | `400`, `403`, `404`, `409` (estado `Deactivated`) |
| `GET` | `/api/v1/companies` | CMP Admin (operación global, bypass auditado) | `200 OK` paginado | `403` |
| `POST` | `/api/v1/companies/{id}/deactivate` | CMP Admin (autorización especial) | `200 OK` | `400` (ya deactivated), `403`, `404` |
| `POST` | `/api/v1/companies/{id}/administrative-reactivation` | CMP Admin con permiso de acceso completo | `200 OK` | `400`, `403`, `404` |

Notas:

- `SuspendCompanyForDelinquency` y `ReactivateFromDelinquency` **no tienen endpoint HTTP**: solo el Worker los dispara (política de mora, Sección 10.2/10.3).
- **Frontera con mora:** la evaluación de facturas vencidas y períodos de gracia pertenece a los módulos `BillingDocuments`/`Subscriptions`; `Companies` actúa únicamente como **ejecutor del estado comercial** de la empresa, recibiendo la orden de suspensión/reactivación ya decidida por la política de mora.
- `404` en lugar de `403` para empresas fuera del contexto: no se revela existencia (evita enumeración de tenants).
- Todos los endpoints exigen JWT contextual; los de CMP Admin además exigen MFA satisfecho en la sesión (Sección 6.4).

### 5.2. Matriz de criterios de aceptación y pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | `Register` con TaxIdentification válida | `Company` en `Active`, evento `CompanyCreated` |
| U2 | `Register` con TaxIdentification ya existente | `RegisterCompanyCommandHandler` rechaza por unicidad global (consulta previa); el índice `ux_companies_tax_identification` es la última línea de defensa ante carreras |
| U3 | `PhoneE164` sin código de país | `ValidationException` del VO |
| U4 | `CountryCode` con 3 letras o minúsculas | `ValidationException` del VO |
| U5 | `SuspendForDelinquency` desde `Active` | Estado `Suspended`, evento `CompanySuspended` |
| U6 | `SuspendForDelinquency` sobre empresa `Deactivated` | `InvalidOperationException` (transición prohibida) |
| U7 | `ReactivateFromDelinquency` sobre `Active` | `InvalidOperationException` (idempotencia) |
| U8 | `Deactivate` sin motivo | `ValidationException` |
| U9 | `AdministrativelyReactivate` sin motivo | `ValidationException` |
| U10 | `UpdateProfile` en estado `Deactivated` | `InvalidOperationException` |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Usuario de empresa A consulta su empresa | `200` con datos de A |
| I2 | Usuario de empresa A consulta empresa B por Id | `404` (RLS no devuelve filas ajenas) |
| I3 | Usuario de empresa A intenta modificar empresa B | `404`/`403`; cero filas afectadas |
| I4 | Consulta sin `app.current_company_id` fijado | 0 filas multi-tenant (fail-closed) |
| I5 | `CompanyId` manipulado en header/body ≠ claim JWT | El backend usa el claim; la manipulación se ignora y se audita |
| I6 | CMP Admin con bypass lista todas las empresas | `200`; existe registro de auditoría del bypass |
| I7 | Bypass sin registro de auditoría | La prueba falla (Sección 14) |
| I8 | Worker procesa evento de empresa B con contexto de B | Solo accede a filas de B |
| I9 | Worker procesa evento de B e intenta escribir en A | 0 filas afectadas (RLS) |
| I10 | 2+ facturas vencidas → `SuspendCompanyForDelinquency` | `BillingDocuments`/`Subscriptions` evalúan facturas vencidas y períodos de gracia; `Companies` ejecuta la transición de estado comercial (`Suspended`) + `CompanySuspended` en Outbox |
| I11 | Regularización de deuda con empresa `Suspended` | Reactivación automática a `Active` + `CompanyReactivated` |
| I12 | `Deactivate` y luego intento de operación comercial | `409`/`409 Conflict` según endpoint; sin reactivación automática |
| I13 | `AdministrativelyReactivate` sin permiso de acceso completo | `403` |
| I14 | `SET LOCAL` fuera de transacción no filtra contexto entre requests | Sin fuga: cada transacción arranca sin contexto heredado |
| I15 | `audit_entries` rechaza `UPDATE`/`DELETE` | Excepción de BD (append-only) |

**Criterios de aceptación generales:**

- Todas las pruebas de aislamiento (I2–I9) son bloqueantes en CI/CD (Sección 22.3).
- Toda transición de estado genera exactamente un evento de integración y un registro de auditoría (idempotencia verificada en U10–U11 del módulo de pruebas).
- Los endpoints de transición por mora no son invocables vía HTTP (verificado en pruebas de contrato).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 4.1 Registro de empresas con datos completos | Secciones 2.1, 2.3 |
| 4.2 CompanyId desde el contexto autenticado, nunca del frontend | Sección 4.1 (capa 2) |
| 6.2/6.3 Contexto de empresa al iniciar sesión o emitir token | Sección 4.1 |
| 7.5 Deny-overrides y techo de capacidades | Sección 4.2 (paso 1) |
| 10.2 Suspensión por 2+ facturas vencidas | Secciones 2.2, 3.1 |
| 10.3 Reactivación automática al regularizar | Secciones 1.4, 2.2 |
| 10.4 Baja lógica sin eliminación física | Secciones 1.4, 2.1 |
| 11.5 Outbox transaccional | Sección 3.3 |
| 14 Auditoría de transiciones y bypass | Secciones 2.1, 4.2 |
| 15.1 Notificación obligatoria de suspensión | Sección 3.3 (`CompanySuspended`) |
| 23.5 UTC estricto | Sección 2.1 (`DateTimeOffset`, `timestamptz`) |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 4 de la Sección 26 (Identity y Authorization).

---

**Fin de la Especificación de Arquitectura N.º 03 — CMP v0.2.1**
