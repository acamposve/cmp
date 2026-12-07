# CMP — Roles y Autorización (RBAC + PBAC)

**Especificación de Arquitectura N.º 05**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–04 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 5 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio y algoritmo de evaluación
3. Roles administrativos globales y roles de empresa
4. Evaluación local en productos satélite vs. evaluación central en CMP
5. Contratos, endpoints REST y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño completo del módulo **Authorization** (`Cmp.Modules.Authorization`), conforme a las Secciones 6.7, 6.8, 7.4, 7.5 y 11.3 de la constitución v0.2.1 y a los Documentos 01–04 (Aprobados). Cubre:

- Modelo de dominio y algoritmo formal de resolución de permisos efectivos.
- Roles administrativos globales, roles estándar de empresa y roles personalizados.
- Evaluación local en productos satélite vs. evaluación central en CMP.
- Contratos públicos, endpoints REST y matriz de pruebas.

Este documento **no** define: la autenticación y emisión de tokens (Doc 04, Aprobado), el catálogo de capacidades por plan (Doc del módulo Subscriptions) ni la distribución de eventos (Doc del módulo Events).

---

## 2. Modelo de dominio y algoritmo de evaluación (`Cmp.Modules.Authorization.Domain`)

### 2.1. Agregados y entidades

```csharp
// Cmp.Modules.Authorization.Domain/Role.cs
public sealed class Role : AggregateRoot
{
    public RoleId Id { get; private set; }                    // UUID v7
    public CompanyId? CompanyId { get; private set; }         // NULL = estándar de plataforma; NOT NULL = personalizado
    public RoleName Name { get; private set; }
    public bool IsStandard { get; private set; }              // is_standard = (company_id IS NULL)
    public IReadOnlyCollection<RolePermission> Permissions => _permissions;

    public static Role CreateStandard(RoleName name, IEnumerable<PermissionKey> permissions) { /* ... */ }
    public static Role CreateCustom(CompanyId companyId, RoleName name) { /* ... */ }
    public void AddPermission(PermissionKey key) { /* ... */ }
    public void RemovePermission(PermissionKey key) { /* ... */ }
}

// Cmp.Modules.Authorization.Domain/MembershipProductRole.cs
public sealed class MembershipProductRole : Entity
{
    public MembershipProductRoleId Id { get; private set; }
    public CompanyMembershipId MembershipId { get; private set; }  // lógica → cmp_identity
    public CompanyId CompanyId { get; private set; }
    public ProductId ProductId { get; private set; }          // lógica → cmp_products
    public RoleId RoleId { get; private set; }                // FK interna → Role
    // Invariante: un rol principal por producto para cada membresía (Sección 7.4)
}

// Cmp.Modules.Authorization.Domain/MembershipPermissionOverride.cs
public sealed class MembershipPermissionOverride : Entity
{
    public MembershipPermissionOverrideId Id { get; private set; }
    public CompanyMembershipId MembershipId { get; private set; }
    public CompanyId CompanyId { get; private set; }
    public PermissionKey Permission { get; private set; }
    public PermissionEffect Effect { get; private set; }      // Allow | Deny (Sección 7.5)
    public DateTimeOffset? ExpiresAt { get; private set; }    // NULL = permanente

    public bool IsVigent(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;
}
```

Invariantes del agregado:

1. Un rol personalizado pertenece a exactamente una empresa; los estándar son compartidos y de solo lectura para las empresas.
2. `MembershipProductRole` garantiza **un rol principal por producto** para cada membresía (Sección 7.4).
3. Un override `Deny` nunca puede ser anulado por otro override `Allow` sobre la misma clave (Deny-overrides, Sección 7.5).
4. Los permisos temporales con `expires_at <= now()` dejan de surtir efecto automáticamente (invariante 2, Sección 2.2).
5. Toda `PermissionKey` sigue el **formato canónico `<product_code>.<module_code>.<action>`** y es **globalmente única en toda la plataforma**, evitando colisiones entre productos en `MembershipPermissionOverride` y en cualquier otro uso del catálogo de permisos.

### 2.2. Algoritmo formal de resolución de permisos efectivos (Sección 7.5)

$$\text{PermisosEfectivos} = \big((\text{PermisosRolPrincipal} \cup \text{OverridesAllowVigentes}) \setminus \text{OverridesDenyVigentes}\big) \cap \text{CapacidadesContratadasActivas}$$

Donde:

- **PermisosRolPrincipal:** permisos del rol principal asignado a la membresía para el producto en cuestión (`MembershipProductRole`).
- **OverridesAllowVigentes:** permisos individuales adicionales con `effect = 'Allow'` y vigentes (`expires_at IS NULL OR expires_at > now()`).
- **OverridesDenyVigentes:** permisos individuales con `effect = 'Deny'` y vigentes.
- **CapacidadesContratadasActivas:** techo de capacidades del plan contratado y activo de la empresa (Sección 7.5).

Invariantes garantizados por el algoritmo:

1. **Deny-overrides:** cualquier `Deny` vigente prevalece sobre cualquier `Allow` o rol. La resta `\ OverridesDenyVigentes` se aplica **después** de la unión, por lo que ningún conjunto de concesiones puede recuperar un permiso denegado.
2. **Expiración temporal:** los permisos con `expires_at <= now()` quedan **inactivos automáticamente** porque la evaluación filtra por vigencia en el momento de la consulta (`IsVigent(now)`). No se requiere ningún job de limpieza para que dejen de surtir efecto; los jobs de limpieza solo archivan registros, nunca condicionan la evaluación.
3. **Techo del plan:** la intersección final con `CapacidadesContratadasActivas` garantiza que ningún rol personalizado ni permiso individual pueda otorgar una capacidad que no esté contratada y activa para la empresa (Sección 7.5).

```csharp
// Cmp.Modules.Authorization.Domain/EffectivePermissionResolver.cs
public static class EffectivePermissionResolver
{
    /// <summary>Resuelve los permisos efectivos según la Sección 7.5.</summary>
    public static IReadOnlySet<PermissionKey> Resolve(
        IReadOnlySet<PermissionKey> rolePermissions,                 // PermisosRolPrincipal
        IEnumerable<MembershipPermissionOverride> overrides,         // Overrides (Allow/Deny)
        IReadOnlySet<PermissionKey> contractedActiveCapabilities,    // Techo del plan
        DateTimeOffset now)
    {
        var vigents = overrides.Where(o => o.IsVigent(now)).ToList();

        var allow = rolePermissions
            .Union(vigents.Where(o => o.Effect == PermissionEffect.Allow)
                           .Select(o => o.Permission));

        var denied = vigents.Where(o => o.Effect == PermissionEffect.Deny)
                            .Select(o => o.Permission)
                            .ToHashSet();

        // Deny-overrides + techo del plan (intersección final).
        return allow.Except(denied)
                    .Intersect(contractedActiveCapabilities)
                    .ToHashSet();
    }
}
```



---

## 3. Roles administrativos globales y roles de empresa

### 3.1. Roles administrativos internos de CMP (Secciones 6.7, 6.8 y 16.3)

| Rol | Alcance | Permisos incluidos | Exclusiones explícitas |
|---|---|---|---|
| `CMP Admin Full` | Global | Acceso completo a todos los módulos. **Único autorizado a:** crear otros `CMP Admin`, anular facturas pagadas, reactivar empresas `Deactivated`, aprobar capacidades de productos, gestionar break-glass. | Ninguna (sujeto a auditoría reforzada en operaciones sensibles). |
| `CMP Admin Operational` | Global (comercial) | Gestión comercial: suscripciones, facturas pendientes, registro de pagos, suspensiones por mora, reactivaciones por regularización, módulos, licencias, soporte de integraciones. | **No** puede crear `CMP Admin`, anular facturas pagadas, reactivar empresas desactivadas ni acceder a configuración de seguridad. |
| `Privacy Administrator` | Privacidad exclusivamente | Gestión de privacidad, consentimientos y solicitudes de titulares (Sección 16.3): ejecutar Crypto-Shredding, atender eliminación/anonimización, gestionar consentimientos. | **Sin** acceso administrativo global ni bypass comercial: no ve datos comerciales de otras empresas ni opera facturación. |

Reglas transversales:

- Solo `CMP Admin Full` crea cuentas `CMP Admin` (Sección 6.7); toda creación/revocación de administradores se audita.
- Los tres roles exigen MFA TOTP o WebAuthn/Passkeys (Sección 6.4) y quedan sujetos a la cuenta break-glass (Doc 04, Sección 4.4).
- `Privacy Administrator` opera con RLS por empresa cuando la solicitud de titular lo requiere, sin `app.bypass_rls` comercial; su acceso a PII está limitado a los fines de la solicitud y se audita íntegramente (Sección 16.3).

### 3.2. Roles estándar de empresa (Sección 7.4)

| Rol | Alcance típico |
|---|---|
| `Company Administrator` | Gestión de usuarios e invitaciones, roles personalizados, perfil de empresa, visualización de facturas y estado comercial de su empresa. No puede exceder el techo del plan. |
| `Manager` | Operación de los módulos contratados, consulta de licencias y usuarios; sin gestión de facturación ni invitaciones. |
| `Operator` | Operación diaria de los módulos contratados; sin permisos de administración. |
| `Viewer` | Solo lectura sobre los módulos contratados. |

**Separación entre rol de gestión de empresa y roles de productos comerciales:** los permisos de administración de la empresa dentro de CMP (gestión de usuarios, invitaciones, roles personalizados, perfil de empresa) se gestionan bajo el **producto reservado de plataforma `cmp-platform`** (claves `<cmp-platform>.<module>.<action>`), y son exclusivos del rol `Company Administrator`. Los roles operativos (`Manager`, `Operator`, `Viewer`) se asignan **por cada producto comercial contratado** mediante `MembershipProductRole` y solo alcanzan los permisos de ese producto. Ambos planos comparten el mismo algoritmo de evaluación (Sección 2.2) y el mismo techo de capacidades, pero no se mezclan: un rol operativo de un producto comercial nunca otorga permisos de administración de la empresa, y viceversa.

Reglas para roles personalizados:

- El `Company Administrator` puede crear roles personalizados **dentro de su empresa** (`company_id NOT NULL`), componiéndolos a partir de permisos ya disponibles en el catálogo.
- Un rol personalizado **nunca** puede exceder el techo de capacidades del plan contratado (invariante 3, Sección 2.2): la creación/edición valida contra las capacidades contratadas y activas.
- Los roles estándar de plataforma no son editables ni eliminables por las empresas.
- Todo cambio de roles, asignaciones y overrides genera auditoría y evento `UserRoleChanged` (Sección 11.4).

---

## 4. Evaluación local en productos satélite vs. evaluación central en CMP

### 4.1. Compilación y firma de permisos efectivos (Secciones 7.5 y 11.7)

CMP compila los **permisos efectivos** (algoritmo de la Sección 2.2) y los incluye, firmados, en los *Signed License Leases* y en los claims de autorización de los tokens contextuales, de modo que los productos satélite validan permisos localmente:

| Elemento | Contenido firmado |
|---|---|
| Permisos efectivos | Conjunto de claves de permiso resultantes del algoritmo (Sección 2.2), ya filtradas por techo de plan. |
| Permisos temporales | Cada permiso temporal vigente se incluye con su `expires_at` explícito, para que el producto lo respete incluso sin conexión a CMP. |
| Versión de evaluación | Número de versión/epoch para detectar drift (Sync Digest, Sección 11.8). |
| Vigencia del lease | 72 horas (Sección 11.7); renovable mientras la sesión y las licencias sigan activas. |

```text
Estructura lógica del claim de autorización dentro del lease firmado:
{
  "company_id": "0193c4d5-...",
  "membership_id": "0193e5f6-...",
  "effective_permissions": ["licenses.activate", "users.invite", ...],
  "temporary_permissions": [
    { "permission": "billing.register_payment", "expires_at": "2026-12-31T23:59:59Z" }
  ],
  "capabilities_version": "v7",
  "issued_at": "...", "expires_at": "+72h"
}
```

Reglas de evaluación local:

- El producto valida permisos **localmente** contra el lease firmado (firma ES256, Doc 04, Sección 4.2) sin consultar a CMP en cada request (Sección 11.3).
- El producto debe respetar los `expires_at` de los permisos temporales **sin consultar a CMP**: al vencer, el permiso deja de aplicarse localmente (invariante 2).
- Durante una indisponibilidad de CMP, el producto continúa operando con el último lease válido (hasta 72 h, Sección 11.7); no se permiten nuevas activaciones ni renovaciones.
- Ante cualquier cambio de rol, override o revocación, CMP emite `UserRoleChanged` (Sección 11.4) vía Outbox → webhooks, y el Sync Digest permite detectar drift (Sección 11.8).

### 4.2. Evaluación central en CMP

- Toda operación dentro de CMP (API y Worker) evalúa permisos centralmente vía `IAuthorizationApi.EvaluatePermissionAsync` (Deny-overrides + techo del plan, Sección 2.2).
- El pipeline de la API evalúa el permiso requerido por endpoint contra el claim `role` + overrides vigentes; el resultado se audita en operaciones sensibles.
- La evaluación central es la fuente de verdad; la evaluación local en productos es una réplica firmada para tolerancia a fallos, nunca autoritativa en caso de divergencia (prevalece el estado de CMP al reconectar).

### 4.3. Evento `UserRoleChanged` (Sección 11.4)

Cualquier cambio de rol, override o revocación emite `UserRoleChanged` vía Transactional Outbox (Sección 11.5):

| Campo | Contenido |
|---|---|
| `company_id` | Empresa afectada |
| `user_id` / `membership_id` | Identificadores técnicos (sin PII, Sección 14) |
| `change_type` | `RoleAssigned` \| `RoleRemoved` \| `OverrideAdded` \| `OverrideRevoked` \| `RolePermissionsChanged` |
| `occurred_at` | UTC (Sección 23.5) |
| `correlation_id` | Correlación de la operación |

Consumidores: productos satélite (actualización de permisos locales vía webhook), módulo Audit, y el mecanismo de Push Revocation cuando el cambio implica pérdida de permisos (Sección 11.8).

---

## 5. Contratos, endpoints REST y matriz de pruebas

### 5.1. Contrato público `IAuthorizationApi`

```csharp
// Cmp.Modules.Authorization.PublicApi/IAuthorizationApi.cs
namespace Cmp.Modules.Authorization.PublicApi;

/// <summary>Contrato público en memoria del módulo Authorization (Doc 01, Sección 4.4).</summary>
public interface IAuthorizationApi
{
    /// <summary>Evalúa un permiso puntual (Deny-overrides + techo del plan, Sección 7.5).
    /// El parámetro productId filtra directamente por las capacidades contratadas de ese producto,
    /// manteniendo simetría con GetEffectivePermissionsAsync.</summary>
    Task<PermissionDecision> EvaluatePermissionAsync(
        Guid membershipId, Guid productId, PermissionKey permission, CancellationToken ct = default);

    /// <summary>Devuelve el conjunto de permisos efectivos de una membresía.</summary>
    Task<IReadOnlySet<PermissionKey>> GetEffectivePermissionsAsync(
        Guid membershipId, Guid productId, CancellationToken ct = default);
}

public sealed record PermissionDecision(bool IsAllowed, string? DenialReason);
```

Consumidores típicos: pipeline de autorización de la API, Worker (autorización de jobs), módulos que consultan capacidades antes de operar.

### 5.2. Endpoints REST

Los endpoints se exponen mediante `MapAuthorizationEndpoints(this IEndpointRouteBuilder)` en `Cmp.Modules.Authorization.Infrastructure` (Doc 01, Sección 4.1). Todos validan estrictamente el aislamiento `CompanyId` del claim JWT (Doc 03, Sección 4.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/roles` | Company Administrator (propia empresa); CMP Admin | `200` roles estándar + personalizados | `403` |
| `POST` | `/api/v1/roles` | Company Administrator | `201` rol personalizado | `400` (permiso fuera del techo del plan), `403`, `409` (nombre duplicado) |
| `PUT` | `/api/v1/roles/{id}` | Company Administrator (rol propio) | `200` | `400`, `403`, `404` |
| `DELETE` | `/api/v1/roles/{id}` | Company Administrator (rol propio, sin asignaciones) | `204` | `403`, `404`, `409` |
| `PUT` | `/api/v1/memberships/{id}/roles` | Company Administrator | `200` asignación de rol por producto | `400`, `403`, `404` |
| `POST` | `/api/v1/memberships/{id}/permissions/overrides` | Company Administrator | `201` override (Allow/Deny, temporal o permanente) | `400` (fuera del techo del plan), `403`, `404` |
| `DELETE` | `/api/v1/memberships/{id}/permissions/overrides/{overrideId}` | Company Administrator | `204` | `403`, `404` |
| `GET` | `/api/v1/memberships/{id}/effective-permissions` | Company Administrator (propia empresa); el propio usuario | `200` permisos efectivos | `403`, `404` |

Reglas de aislamiento:

- Todo endpoint valida que el `CompanyId` del claim coincida con la empresa del recurso; un `membership_id` de otra empresa responde `404` (anti-enumeración, Doc 03, Sección 5.1).
- Solo CMP Admin puede operar sobre membresías de cualquier empresa (bypass auditado, Doc 03, Sección 4.2).
- La creación/edición de roles y overrides valida contra el techo de capacidades contratadas (invariante 3).

### 5.3. Matriz de pruebas

**Pruebas unitarias (algoritmo y dominio):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Allow de rol + sin overrides | Permiso efectivo si está en el techo del plan |
| U2 | Deny de override sobre permiso de rol | **Deny-overrides:** permiso NO efectivo |
| U3 | Deny de override + Allow de otro override | Permiso NO efectivo (Deny prevalece) |
| U4 | Allow temporal vigente | Permiso efectivo hasta `expires_at` |
| U5 | Allow temporal con `expires_at <= now()` | Permiso inactivo automáticamente (sin job) |
| U6 | Deny temporal vencido | El permiso vuelve a evaluarse por rol (el Deny caducó) |
| U7 | Rol con permiso fuera del techo del plan | Permiso NO efectivo (intersección final) |
| U8 | Override Allow fuera del techo del plan | Permiso NO efectivo (techo prevalece) |
| U9 | Rol personalizado con capacidad no contratada | La creación/edición rechaza el permiso |
| U10 | Dos roles de productos distintos para la misma membresía | Cada producto evalúa su rol principal (sin interferencia) |
| U11 | Override permanente (`expires_at = NULL`) | Vigente indefinidamente hasta revocación |
| U12 | `IsVigent` en el límite exacto (`expires_at == now`) | No vigente (borde inclusivo) |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Evaluación con contexto de empresa A | Solo considera roles/overrides de A (RLS) |
| I2 | Override de empresa B visible desde contexto A | 0 filas (RLS); `404` |
| I3 | Creación de rol personalizado con permiso no contratado | `400` (techo del plan) |
| I4 | Expiración de permiso temporal sin job de limpieza | La evaluación deja de concederlo inmediatamente tras `expires_at` |
| I5 | Deny vigente + rol con Allow | Denegado (Deny-overrides) |
| I6 | Deny vencido + rol con Allow | Permitido (el Deny caducó) |
| I7 | Cambio de plan que retira capacidad | Permiso desaparece de los efectivos en la siguiente evaluación |
| I8 | Cambio de rol emite `UserRoleChanged` | Evento en Outbox dentro de la misma transacción |
| I9 | Producto recibe `UserRoleChanged` vía webhook | Actualiza permisos locales; Sync Digest consistente |
| I10 | Lease firmado con permiso temporal | El producto lo respeta y lo retira al vencer sin consultar CMP |
| I11 | Indisponibilidad de CMP con lease vigente (< 72 h) | Producto opera con permisos locales; sin nuevas activaciones |
| I12 | Usuario de empresa A consulta roles de empresa B | `404` (aislamiento) |
| I13 | CMP Admin Operational intenta crear CMP Admin | `403` (solo CMP Admin Full) |
| I14 | Privacy Administrator intenta operar facturación | `403` (sin bypass comercial) |
| I15 | CMP Admin Full anula factura pagada | Permitido, con auditoría reforzada |

**Criterios de aceptación generales:**

- Las pruebas de Deny-overrides (U2–U4), expiración (U5, U12, I-*) y techo del plan (U7–U9, I3) son bloqueantes en CI/CD (Sección 22.3).
- Ningún endpoint de roles/overrides acepta `CompanyId` distinto al del claim JWT (verificado en pruebas de contrato y aislamiento).
- Todo cambio de autorización genera auditoría + `UserRoleChanged` (idempotencia verificada).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 6.7 Roles administrativos diferenciados; solo Full crea CMP Admin | Sección 3.1 |
| 6.8 / 16.3 Privacy Administrator sin acceso global | Sección 3.1 |
| 7.4 Roles estándar y personalizados; un rol principal por producto | Secciones 2.1, 3.2 |
| 7.5 Deny-overrides + techo de capacidades | Secciones 2.2, 4.1 |
| 7.2/7.3 Límite de usuarios (validado en Identity, Doc 04) | Referencia cruzada |
| 11.3 Validación local en productos | Sección 4.1 |
| 11.4 Eventos con JSON Schema (`UserRoleChanged`) | Sección 4.3 |
| 11.5 Outbox transaccional | Sección 4.3 |
| 11.7 Leases firmados con permisos y vencimientos | Sección 4.1 |
| 14 Sin PII en eventos y auditoría | Sección 4.3 |
| 23.5 UTC estricto (`expires_at`, `occurred_at`) | Secciones 2.1, 4.3 |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 6 de la Sección 26 (Products y Modules).

---

**Fin de la Especificación de Arquitectura N.º 05 — CMP v0.2.1**
