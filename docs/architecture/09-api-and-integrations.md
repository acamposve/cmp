# CMP — API e Integraciones

**Especificación de Arquitectura N.º 09**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–08 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 9 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio de credenciales M2M (`Cmp.Modules.Integrations.Domain`)
3. Ciclo de vida de secretos M2M (Sección 11.2)
4. Modelo dual de autenticación y autorización en `/api/v1/` (Secciones 11.2 y 11.3)
5. Endpoint de detección de drift (`Sync Digest`, Sección 11.8)
6. Gobernanza OpenAPI, versionado, estándar de errores y matriz de pruebas
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **Integrations** (`Cmp.Modules.Integrations`) y las reglas transversales de la API `/api/v1/`, conforme a las Secciones 11.1, 11.2, 11.3, 11.8 y 24.2 de la constitución v0.2.1 y a los Documentos 01–08 (Aprobados). Cubre:

- Agregado `M2mCredential` y ciclo de vida de secretos M2M (generación CSPRNG, hash seguro, rotación sin downtime).
- Modelo dual de autenticación y autorización de `/api/v1/` (usuario humano, M2M puro y dual M2M + contexto de usuario).
- Enforcement de capacidades aprobadas (Sección 11.3) como middleware de la API.
- Endpoint de detección de drift `Sync Digest` (Sección 11.8) y flujo de reconciliación.
- Gobernanza OpenAPI, versionado por URL, estándar de errores RFC 9457 y matriz de pruebas.

Este documento **no** define: la emisión de tokens de usuario y MFA (Doc 04), la compilación de permisos efectivos (Doc 05), el ciclo de vida de suscripciones y licencias (Doc 07), el motor de mora (Doc 08) ni la infraestructura de los productos satélite.

---

## 2. Modelo de dominio de credenciales M2M (`Cmp.Modules.Integrations.Domain`)

### 2.1. Agregado `M2mCredential`

```csharp
// Cmp.Modules.Integrations.Domain/M2mCredential.cs
public sealed class M2mCredential : AggregateRoot
{
    public CredentialId Id { get; private set; }              // UUID v7
    public ProductId ProductId { get; private set; }          // lógica → cmp_products (R8, Doc 02)
    public string ClientId { get; private set; }              // identificador público, único (ux_m2m_credentials_client_id)
    public byte[] SecretHash { get; private set; }            // hash seguro; el secreto en claro NUNCA se persiste
    public IReadOnlyList<ProductCapabilityApproval> ApprovedCapabilities => _approvals;
    public M2mCredentialStatus Status { get; private set; }   // Active | Rotated | Revoked | Expired
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset? GraceRotationEndsAt { get; private set; } // ventana de coexistencia en rotación
    public byte[]? RotatedSecretHash { get; private set; }    // hash del secreto anterior durante la ventana de gracia

    public static M2mCredential Create(ProductId productId, string clientId,
        byte[] secretHash, DateTimeOffset? expiresAt) { /* ... */ }

    /// <summary>Rotación sin downtime: el ClientId es ESTABLE (no cambia); se reemplaza el secreto
    /// en el lugar. El secreto anterior (RotatedSecretHash) sigue autenticando hasta GraceRotationEndsAt
    /// y el nuevo (SecretHash) es válido de inmediato: hasta dos secretos activos simultáneos
    /// sobre el mismo ClientId (Sección 11.2).</summary>
    public void StartRotation(byte[] newSecretHash, DateTimeOffset graceEndsAt) { /* ... */ }

    public void Revoke(string reason, Guid performedBy) { /* ... */ }
    public void Expire() { /* ... */ }
    public bool IsUsable(DateTimeOffset now) { /* ... */ }    // Active y dentro de vigencia/gracia
    public bool HasCapability(string capabilityKey) { /* ... */ }
}
```

Estados de la credencial: `Active` (vigente), `Rotated` (reemplazada; válida solo dentro de `GraceRotationEndsAt`), `Revoked` (revocada administrativamente, irreversible) y `Expired` (vencida por `expires_at`). El DDL canónico es `cmp_integrations.m2m_credentials` (Doc 02, Sección 3.9ter); en la próxima revisión del Documento 02 se amplía con la columna `rotated_secret_hash` (hash con pepper del secreto anterior durante la ventana de coexistencia) y el valor `Rotated` en `status`.

**Estabilidad del `ClientId` durante la rotación (Sección 3.3):** el `ClientId` es el **identificador público estable** de la credencial M2M y **no cambia durante la rotación de secretos**. La rotación reemplaza el secreto en el lugar: durante la ventana de coexistencia (`grace_rotation_ends_at`), la credencial mantiene **hasta dos secretos activos simultáneos** — el secreto nuevo (`SecretHash`, estado `Active`) y el secreto anterior (`RotatedSecretHash`, estado `Rotated` hasta `grace_rotation_ends_at`) — ambos verificables contra el mismo `ClientId`. El producto satélite **nunca debe cambiar su identificador público** en cada rotación de secreto: solo renueva el secreto que custodia. Un `ClientId` nuevo se genera únicamente al crear una credencial nueva (p. ej., una credencial adicional por entorno de despliegue), nunca como efecto colateral de una rotación.

### 2.2. Entidad `ProductCapabilityApproval`

```csharp
// Cmp.Modules.Integrations.Domain/ProductCapabilityApproval.cs
public sealed class ProductCapabilityApproval : Entity
{
    public ProductCapabilityApprovalId Id { get; private set; } // UUID v7
    public ProductId ProductId { get; private set; }
    public string CapabilityKey { get; private set; }         // <product_code>.<module_code>.<action> (Doc 06, Sección 4)
    public Guid ApprovedByUserId { get; private set; }        // solo CMP Admin Full (Doc 06, Sección 4)
    public DateTimeOffset ApprovedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public bool IsActive(DateTimeOffset now) { /* ... */ }    // aprobada y no revocada
}
```

Las capacidades aprobadas en `cmp_integrations.product_capability_approvals` (Doc 02, Sección 3.9ter) constituyen el **techo de alcance M2M**: una credencial nunca puede invocar una capacidad que no esté aprobada para su producto (Sección 11.3). La aprobación de capacidades es exclusiva de `CMP Admin Full` (Doc 05, Sección 3.1; Doc 06, Sección 4).

### 2.3. Máquina de estados de `M2mCredential`

```mermaid
stateDiagram-v2
    [*] --> Active : Create (secreto mostrado una sola vez)
    Active --> Active : StartRotation (mismo ClientId; nuevo secreto activo de inmediato)
    Active --> Rotated : Fin de GraceRotationEndsAt (el secreto anterior deja de autenticar)
    Rotated --> Revoked : Fin de GraceRotationEndsAt (revocación automática del secreto anterior)
    Active --> Revoked : Revoke (compromiso o baja del producto)
    Active --> Expired : expires_at vencido
    Rotated --> Expired : grace_rotation_ends_at vencido sin revocación explícita
    Revoked --> [*]
    Expired --> [*]
    note right of Active
        Rotación sin downtime: el ClientId es ESTABLE.
        Durante la ventana de gracia coexisten hasta DOS
        secretos activos sobre el mismo ClientId
        (nuevo en SecretHash + anterior en RotatedSecretHash).
        El producto solo renueva el secreto, nunca el ClientId.
    end note
```

---

## 3. Ciclo de vida de secretos M2M (Sección 11.2)

### 3.1. Generación y visualización única

1. **Generación CSPRNG de alta entropía:** el secreto se genera con un generador criptográficamente seguro (`RandomNumberGenerator.Fill` en .NET) con **256 bits de entropía** (32 bytes), codificados en Base64Url para transporte seguro en cabeceras HTTP. El `ClientId` es un identificador público no secreto, único globalmente (`ux_m2m_credentials_client_id`).
2. **Visualización una sola vez:** el secreto en claro se devuelve **únicamente** en la respuesta de creación (`POST /api/v1/integrations/credentials`) y de rotación (`POST /api/v1/integrations/credentials/{id}/rotate`), dentro del cuerpo de esa única respuesta HTTP. Nunca se persiste en claro, nunca se recupera por consulta posterior, y no aparece en logs, auditoría ni eventos. Si el producto lo pierde, la única vía es rotar.
3. **Confirmación de recepción:** la respuesta incluye un hash de verificación (primeros 8 caracteres del SHA-256 del secreto) para que el producto confirme que copió el secreto antes de cerrar la ventana de visualización.

### 3.2. Almacenamiento: hash criptográfico seguro

| Aspecto | Decisión | Justificación técnica |
|---|---|---|
| Algoritmo | **HMAC-SHA256 con pepper** (pepper en Secret Manager, rotación de pepper independiente) | La verificación M2M ocurre en **cada request** de producto satélite (alto volumen, baja latencia requerida). Argon2id (elegido para contraseñas humanas, Doc 04, Sección 2.3) está diseñado para resistir ataques offline con diccionarios de contraseñas humanas de baja entropía; su coste de memoria (19 MiB) y CPU por verificación es innecesario y dañino para secretos de 256 bits generados por CSPRNG, que ya son inmunes a ataques de diccionario. HMAC-SHA256 verifica en microsegundos y es constante-time. |
| Parámetros | `secret_hash = HMAC-SHA256(pepper, secret)`; pepper de 256 bits en Secret Manager, rotación de pepper planificada (re-hash diferido) | El pepper fuera de la BD neutraliza la exfiltración de la tabla `m2m_credentials`: con solo `secret_hash` no se puede verificar ni reconstruir el secreto. |
| Alternativa descartada | Argon2id para M2M | Latencia de verificación (~50–100 ms) inaceptable en el hot path de autenticación M2M; sin beneficio real frente a secretos de 256 bits aleatorios. |
| Comparación | Verificación en tiempo constante (`CryptographicOperations.FixedTimeEquals`) para evitar timing attacks | Requisito estándar de verificación de secretos. |

El secreto en claro existe únicamente: (a) en memoria durante la generación, (b) en la única respuesta HTTP de creación/rotación. El hash con pepper se persiste en `secret_hash` (Doc 02, Sección 3.9ter). El pepper vive en Secret Manager (Sección 25.1), nunca en la base de datos ni en configuración de aplicación.

### 3.3. Rotación sin downtime (ventana de coexistencia configurable)

```mermaid
sequenceDiagram
    autonumber
    participant ADM as CMP Admin Full
    participant API as CMP API (Integrations)
    participant P as Producto satélite
    participant DB as PostgreSQL (cmp_integrations)

    ADM->>API: POST /api/v1/integrations/credentials/{id}/rotate (grace_hours)
    API->>API: Genera nuevo secreto CSPRNG (256 bits)
    API->>DB: Mismo ClientId: SecretHash ← nuevo secreto (Active) + RotatedSecretHash ← secreto anterior (grace_rotation_ends_at = now + grace)
    API-->>ADM: 201 con el MISMO ClientId + nuevo Secret (única visualización)
    ADM->>P: Entrega el nuevo secreto al producto (canal seguro externo a CMP)
    P->>API: Opera con el nuevo secreto (validación en paralelo)
    Note over API: Durante la ventana, AMBOS secretos autentican contra el MISMO ClientId<br/>(nuevo en Active + anterior en Rotated hasta grace_rotation_ends_at)
    Note over DB: Al vencer grace_rotation_ends_at: el secreto anterior → Revoked (job automático)
```

Reglas de rotación:

1. **Estabilidad del `ClientId`:** la rotación **nunca** cambia el `ClientId`: es el identificador público estable del producto ante CMP. El producto satélite no modifica su configuración de `ClientId` en ninguna rotación; solo renueva el secreto que custodia. Un `ClientId` nuevo solo existe al crear una credencial nueva.
2. **Hasta dos secretos activos simultáneos:** durante la ventana de coexistencia (`grace_rotation_ends_at`, por defecto 72 h, configurable por rotación), la credencial verifica el secreto presentado contra **ambos** hashes (`SecretHash` del secreto nuevo y `RotatedSecretHash` del secreto anterior, ambos con pepper, Sección 3.2): el nuevo autentica de inmediato y el anterior sigue autenticando hasta el vencimiento de la ventana. El job `CredentialRotationSweeper` del `CMP Worker` revoca automáticamente el secreto anterior al vencer la ventana (purga `RotatedSecretHash`).
3. **Revocación inmediata:** ante compromiso sospechado, `Revoke` es inmediato, invalida **ambos** secretos y no respeta ventana de gracia (auditoría reforzada, Sección 14).
4. **Idempotencia y unicidad:** `ux_m2m_credentials_client_id` garantiza unicidad global del `ClientId`; la rotación es idempotente respecto al identificador (re-rotar durante una ventana activa reinicia la ventana con un secreto nuevo y purga el secreto anterior, manteniendo el máximo de dos secretos simultáneos).
5. **Expiración:** `expires_at` opcional para credenciales temporales (p. ej., pruebas de integración de un producto); el job las marca `Expired` al vencer.

---

## 4. Modelo dual de autenticación y autorización en `/api/v1/` (Secciones 11.2 y 11.3)

### 4.1. Los tres modos de autenticación

Cada endpoint de `/api/v1/` declara explícitamente su modo de autenticación en OpenAPI (extensión `x-cmp-auth`); el pipeline de la API lo enforcea. Los tres modos:

**Modo 1 — Usuario Humano (Portal CMP):** JWT contextual emitido por `Identity` (Doc 04, Sección 4.1): `sub`, `company_id`, `membership_id`, `role`, `amr`, `jti`. La autorización evalúa los permisos efectivos del rol en el contexto (Doc 05, Sección 2.2) con el techo de capacidades del plan. Es el modo del portal administrativo (frontend React).

**Modo 2 — M2M Puro (Producto Satélite → CMP):** `ClientId` + `ClientSecret` (cabecera `Authorization: Basic` sobre HTTPS, o token M2M de corta duración intercambiado previamente por `POST /api/v1/integrations/token`). Para operaciones de sistema sin usuario final: declarar capacidades (Doc 06, Sección 4), solicitar renovación de leases (Doc 07, Sección 5.3), consultar `sync-digest` (Sección 5 de este documento). La autorización exige: credencial `IsUsable` + capacidad aprobada en `approved_capabilities` (Sección 4.4).

**Modo 3 — Dual (M2M + Contexto de Usuario):** operaciones iniciadas desde un producto satélite **en nombre de un usuario** (p. ej., `POST /api/v1/module-requests`, Doc 07, Sección 4.1). El request transporta simultáneamente: (a) la identidad M2M del producto (`ClientId`/`ClientSecret` o token M2M) y (b) el Access Token contextual del usuario (JWT con `sub`, `company_id`, `role`, `amr`, Doc 04, Sección 4.1). Ambas identidades se validan **simultáneamente** y ambas quedan auditadas (Sección 14: actor humano + proceso). Si cualquiera de las dos falla, el request se rechaza (`401`/`403`).

| Modo | Credenciales | Casos de uso | Autorización |
|---|---|---|---|
| 1 — Usuario humano | JWT contextual (5–15 min, Doc 04) | Portal CMP, frontend administrativo | Permisos efectivos del rol (Doc 05) |
| 2 — M2M puro | `ClientId` + `ClientSecret` (o token M2M) | Capacidades, leases, sync-digest, webhooks entrantes | `approved_capabilities` de la credencial (Sección 11.3) |
| 3 — Dual | M2M + JWT contextual del usuario | Operaciones iniciadas en el producto en nombre de un usuario | **Ambas**: capacidad M2M aprobada **y** permisos efectivos del usuario |

### 4.2. Transporte de credenciales M2M

| Mecanismo | Detalle |
|---|---|
| Directo | `Authorization: Basic base64(client_id:client_secret)` sobre HTTPS estricto; verificación HMAC-SHA256 con pepper en tiempo constante (Sección 3.2). |
| Token M2M intercambiado | `POST /api/v1/integrations/token` con `ClientId`/`ClientSecret` devuelve un token M2M opaco de corta duración (10 min) que evita transmitir el secreto en cada request; el token se valida contra una caché de hashes (mismo patrón que los refresh tokens, Doc 04, Sección 2.3). |
| Combinación con usuario (Modo 3) | Cabeceras simultáneas: `Authorization: Bearer <m2m_token>` + `X-CMP-User-Context: Bearer <jwt_contextual>`. El middleware resuelve ambas identidades y exige que el `company_id` del JWT contextual coincida con la empresa del recurso. |

### 4.3. Pipeline de autenticación/autorización de `/api/v1/`

```mermaid
flowchart TD
    A[Request HTTPS] --> B{Authorization presente?}
    B -->|JWT de usuario| C[Modo 1: validar firma ES256 via JWKS, exp, iss, aud]
    B -->|Bearer M2M / Basic| D[Modo 2/3: verificar ClientId + HMAC-SHA256 con pepper]
    C --> E[Aislamiento: company_id del claim]
    D{Dual? X-CMP-User-Context presente} -->|Sí| F[Validar AMBAS: credencial M2M + JWT contextual]
    D -->|No| G[Modo 2: solo M2M]
    E --> H[Middleware de capacidades M2M]
    F --> H
    G --> H
    H --> I{Capacidad del endpoint en approved_capabilities?}
    I -->|No| J[403 CapabilityNotApproved]
    I -->|Sí| K[Modo 1: permisos efectivos Doc 05 / Modo 2: proceder]
    K --> L[Endpoint handler + auditoría]
```

### 4.3.1. Enforcement de capacidades aprobadas (Sección 11.3)

Middleware `RequiredCapabilityFilter` que se aplica a cada endpoint M2M/dual:

```csharp
// Cmp.Api/Middleware/CapabilityEnforcementMiddleware.cs
public sealed class CapabilityEnforcementMiddleware
{
    /// <summary>Verifica que la credencial M2M autenticada posea aprobada la capacidad
    /// requerida por el endpoint (Sección 11.3). Toda capacidad NUEVA exige aprobación
    /// explícita de CMP Admin Full; solo los cambios compatibles de metadatos/descripción
    /// de capacidades ya aprobadas no requieren re-aprobar credenciales M2M (Doc 06, Sección 4.2).</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var required = endpoint.Metadata.GetMetadata<RequiredCapabilityAttribute>()?.CapabilityKey;
        if (required is null) { await next(context); return; }   // endpoint sin capacidad M2M

        var credential = context.Features.Get<M2mCredentialFeature>()?.Credential
            ?? throw new UnauthorizedException("M2M credential required");

        if (!credential.HasCapability(required))
            throw new ForbiddenException($"Capability '{required}' not approved for this product");
        // 403 sin revelar el catálogo completo de capacidades (anti-enumeración)
        await next(context);
    }
}

[AttributeUsage(AttributeTargets.Endpoint)]
public sealed class RequiredCapabilityAttribute(string capabilityKey) : Attribute
{
    public string CapabilityKey { get; } = capabilityKey; // p. ej. "cmp-portal.module-requests.create"
}
```

Reglas del enforcement:

1. La capacidad requerida se declara **por endpoint** en OpenAPI (`x-cmp-capability`); el filtro la compara contra `approved_capabilities` de la credencial (y contra `product_capability_approvals` activas del producto).
2. **Toda capacidad nueva declarada por un producto exige aprobación explícita de `CMP Admin Full` antes de poder usarse** (Sección 11.3; Doc 06, Sección 4.1: la declaración es una propuesta `PendingApproval` que no otorga derechos hasta su aprobación). Lo único que **no** requiere re-aprobar las credenciales M2M son los **cambios compatibles en metadatos/descripción de capacidades ya aprobadas** (p. ej., ampliar la descripción o documentación sin alterar la semántica de la clave `<product_code>.<module_code>.<action>`): estos no invalidan contratos ni credenciales vigentes (Doc 06, Sección 4.2). Cualquier cambio **incompatible** — nueva capacidad, cambio de semántica, eliminación o cambio de formato de clave — exige nueva aprobación de `CMP Admin Full` y, si afecta contratos de integración, nueva versión de contrato (Sección 11.1).
3. La denegación por capacidad es `403` con código `capability_not_approved`, sin revelar qué capacidades existen (anti-enumeración).
4. El resultado del enforcement se audita (Sección 14): credencial, endpoint, capacidad evaluada y resultado.
5. El techo de capacidades contratadas del plan (Doc 05, Sección 2.2) aplica además para el Modo 1: los permisos efectivos del usuario nunca superan las capacidades contratadas.

---

## 5. Endpoint de detección de drift (`Sync Digest`, Sección 11.8)

### 5.1. Propósito

La constitución (Sección 11.8) exige un mecanismo ligero para detectar desincronizaciones (drift) entre los productos satélite y CMP **sin transferir cargas completas**: un hash de estado por empresa que el producto compara contra su caché local cifrada, disparando resincronización completa solo ante divergencia.

### 5.2. Endpoint

```
GET /api/v1/companies/{companyId}/sync-digest?productId={productId}
```

- **Autenticación:** Modo 2 (M2M puro) con capacidad `integrations.sync-digest.read` aprobada; el `productId` de la credencial debe coincidir con el solicitado (una credencial solo consulta el digest de su propio producto).
- **Aislamiento:** el `companyId` se valida contra el alcance del producto (empresas con licencias activas de ese producto); una empresa fuera de alcance responde `404` (anti-enumeración, Doc 03, Sección 5.1).
- **Respuesta exitosa:** `200` con el digest, o `304 Not Modified` si el request incluye `If-None-Match: "<digest>"` y el digest no cambió (ETag débil sobre el hash).

```json
{
  "companyId": "0193c4d5-...",
  "productId": "0193b2c3-...",
  "digest": "sha256:9f2c...",
  "stateEpoch": 42,
  "computedAt": "2026-12-04T10:00:00Z",
  "schemaVersion": 1
}
```

### 5.3. Cálculo del hash SHA-256 determinista

El digest es un **hash SHA-256 determinista** del estado autoritativo de la empresa para el producto solicitante. La entrada se serializa canónicamente (JSON con claves ordenadas, sin espacios, UTF-8, fechas en epoch UTC) para que el mismo estado produzca siempre el mismo hash:

```
digest_input = {
  "company_status": "Active",                          // estado de la empresa (Doc 03)
  "active_licenses": [                                 // licencias Active del producto, ordenadas por license_id
    { "license_id": "...", "module_id": "...", "coverage_end_at": 1798761599 }
  ],
  "active_subscriptions": [ /* análogas, ordenadas por subscription_id */ ],
  "effective_permissions_epoch": 17,                   // época de permisos efectivos (Doc 05)
  "user_quota_limit": 25,                              // cupo global de usuarios (Doc 07, Sección 6.1)
  "schema_version": 1
}
digest = "sha256:" + SHA256(canonical_json(digest_input))
```

Componentes del estado autoritativo:

| Componente | Fuente | Justificación |
|---|---|---|
| `CompanyStatus` | `Companies` (`cmp_companies.companies.status`) | La suspensión por mora o baja debe propagarse al producto |
| `ActiveSubscriptions/Licenses` | `Subscriptions`/`Licenses` (Doc 07) | Estado de licencias y cobertura que el producto enforcea localmente |
| `EffectivePermissionsEpoch` | `Authorization` (Doc 05) | Un cambio de permisos/roles incrementa la época; el digest cambia sin transferir la lista completa |
| `UserQuotaLimit` | `Subscriptions` (Doc 07, Sección 6.1) | El cupo condiciona invitaciones (Doc 04, Sección 5.1) |

Reglas de cálculo:

1. **Determinismo:** orden canónico de colecciones (por identificador), serialización JSON canónica, `schema_version` incluido en el hash. Cualquier cambio de formato de serialización implica `schema_version` nuevo.
2. **`stateEpoch`:** contador monótono por empresa que se incrementa en cada cambio de estado autoritativo (licencia activada/suspendida, cambio de permisos, cambio de cupo, cambio de estado de empresa); permite detectar cambios sin recalcular el hash completo y sirve como `ETag`.
3. **Cobertura por producto:** el digest incluye únicamente las licencias/módulos del producto solicitante; el digest global de la empresa (sin `productId`) agrega todos los productos y se reserva para el portal CMP.
4. **Sin PII:** el digest es un hash; la entrada canónica contiene solo identificadores técnicos y estados (Sección 14).

### 5.4. Flujo de reconciliación

```mermaid
sequenceDiagram
    autonumber
    participant P as Producto satélite
    participant API as CMP API (Integrations)
    participant CACHE as Caché local cifrada del producto

    loop Cada X minutos (configurable, p. ej. 15 min)
        P->>API: GET /sync-digest (If-None-Match: digest local)
        alt Digest idéntico
            API-->>P: 304 Not Modified (latencia mínima, sin payload de estado)
            P->>P: Continúa con su estado local (lease vigente)
        else Digest difiere
            API-->>P: 200 + nuevo digest + stateEpoch
            P->>API: Descarga estado completo (licencias, permisos, cupo)
            P->>API: POST /api/v1/licenses/lease (renueva SignedLicenseLease, Doc 07)
            P->>CACHE: Actualiza caché cifrada (claves fuera de los datos, Sección 11.8)
        end
    end
    Note over P,API: Push Revocation (Sección 11.8) cubre las revocaciones críticas<br/>con latencia mínima; el sync-digest es la red de seguridad periódica
```

Reglas de reconciliación:

1. **Frecuencia configurable por producto** (por defecto 15 min, Sección 25.4); el endpoint es de lectura ligera (una consulta indexada + hash) y cacheable (`ETag`/`304`).
2. **Coincidencia:** el producto responde `304`/hash idéntico con latencia mínima; no se transfiere estado.
3. **Divergencia:** el producto descarga el estado completo autoritativo y solicita renovación de `SignedLicenseLease` (Doc 07, Sección 5.3); la reconciliación es idempotente.
4. **Complemento, no sustituto:** el Push Revocation (Sección 11.8, Doc 07, Sección 5.3) sigue siendo el mecanismo de latencia mínima para revocaciones críticas; el sync-digest cubre drift silencioso (eventos perdidos, particiones, fallos de webhook).
5. **Cachés locales cifradas** con claves protegidas fuera de los datos cifrados (Sección 11.8): el digest se almacena junto al estado cifrado; la clave nunca viaja con los datos.

---

## 6. Gobernanza OpenAPI, versionado, estándar de errores y matriz de pruebas

### 6.1. Gobernanza OpenAPI (Sección 11.1; Doc 01, Sección 8)

| Aspecto | Decisión |
|---|---|
| Fuente de verdad | `contracts/openapi/v1/cmp-api.v1.yaml`, escrita a mano; el código la implementa y `Cmp.ContractTests` verifica conformidad bidireccional (Doc 01, Sección 7.4) |
| Validación en CI | `scripts/validate-contracts.sh`: pruebas estructurales de `Cmp.ContractTests`, Spectral si está instalado y compatibilidad `oasdiff` si está instalado y se configura `OASDIFF_BASE_SPEC`; una incompatibilidad frente a una versión publicada **bloquea el merge** |
| Changelog | `contracts/openapi/v1/changelog.md` actualizado en cada PR que toca contratos |
| Extensiones CMP | `x-cmp-auth` (modo de autenticación), `x-cmp-capability` (capacidad M2M requerida), `x-cmp-audit` (nivel de auditoría) |
| Documentación | Portal técnico como Markdown en el monorepo (Sección 12): OpenAPI, JSON Schema, autenticación, webhooks, catálogo de capacidades |

### 6.2. Versionado por URL y compatibilidad (Secciones 11.1 y 24.2)

1. **Versionado por URL:** `/api/v1/` es la única versión inicial. Los cambios incompatibles requieren nueva versión (`/api/v2/`); nunca se muta un contrato publicado.
2. **Convivencia de versiones:** durante la transición, `/api/v1/` y `/api/v2/` coexisten; cada versión tiene su especificación OpenAPI publicada (`contracts/openapi/vN/`) y su changelog. La política de retiro de versiones se define en la Sección 25.4 (pendiente); regla provisional: una versión antigua se retira cuando ningún producto activo la consuma, con aviso previo de al menos 90 días.
3. **Compatibilidad hacia atrás dentro de una versión:** se permiten únicamente cambios aditivos (campos opcionales nuevos, endpoints nuevos, valores de enumeración nuevos documentados como compatibles). Quedan prohibidos: renombrar/eliminar campos, hacer obligatorio un campo opcional, cambiar tipos o semántica de errores.
4. **Eventos:** los Integration Events llevan `schemaVersion` en el sobre común (Sección 11.4); la política de compatibilidad y retiro de versiones de eventos es la misma (Sección 25.4).
5. **Identificadores:** UUID v7 en identificadores internos y públicos; conocer un UUID no otorga autorización (Sección 24.1).

### 6.3. Estándar de errores RFC 9457 (`application/problem+json`)

Todo error de `/api/v1/` responde `application/problem+json` (RFC 9457) con esta forma canónica:

```json
{
  "type": "https://cmp.example.com/errors/capability-not-approved",
  "title": "Capability not approved",
  "status": 403,
  "detail": "The M2M credential does not include the required capability.",
  "instance": "/api/v1/module-requests",
  "correlationId": "0193f7a8-...",
  "code": "capability_not_approved"
}
```

Reglas del estándar de errores:

1. **`correlationId` obligatorio** en todo error (y en toda respuesta exitosa como cabecera `X-Correlation-Id`): se propaga en logs, auditoría y eventos (Sección 11.4), permitiendo trazabilidad end-to-end.
2. **Sin filtración de stack traces ni PII:** los mensajes son agnósticos y estables; los detalles técnicos (excepciones, SQL, rutas internas) van solo a los logs con OTel (Sección 20), nunca al cuerpo de la respuesta.
3. **Códigos de error estables:** `code` es un identificador estable (`capability_not_approved`, `company_suspended`, `invoice_already_paid`, `duplicate_external_ref`, `isolation_violation`); los productos satélite programan contra `code`, no contra el texto de `title`/`details`.
4. **Mapeo de excepciones de dominio:** `ValidationException → 400`, `UnauthorizedException → 401`, `ForbiddenException → 403`, `NotFoundException → 404` (anti-enumeración: nunca `403` por aislamiento, siempre `404`), `ConflictException → 409`.
5. **`404` anti-enumeración:** el aislamiento `CompanyId` (Doc 03, Sección 5.1) responde `404`, nunca `403`, para no revelar la existencia de recursos de otras empresas.

### 6.4. Contrato público `IIntegrationsApi`

```csharp
// Cmp.Modules.Integrations.PublicApi/IIntegrationsApi.cs
namespace Cmp.Modules.Integrations.PublicApi;

/// <summary>Contrato público en memoria del módulo Integrations (Doc 01, Sección 4.2).
/// Consumido por Identity (validación M2M), Authorization (techo de capacidades)
/// y el pipeline de la API. Solo lectura.</summary>
public interface IIntegrationsApi
{
    Task<M2mCredentialSummaryDto?> GetByClientIdAsync(string clientId, CancellationToken ct = default);
    Task<bool> ValidateSecretAsync(string clientId, string secret, CancellationToken ct = default);
    Task<bool> HasCapabilityAsync(string clientId, string capabilityKey, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetApprovedCapabilitiesAsync(Guid productId, CancellationToken ct = default);
}

public sealed record M2mCredentialSummaryDto(
    Guid Id, Guid ProductId, string ClientId, string Status,
    DateTimeOffset? ExpiresAt, DateTimeOffset? GraceRotationEndsAt,
    IReadOnlyList<string> ApprovedCapabilities);
```

Consumidores: `Identity` (emisión de tokens M2M), pipeline de la API (autenticación Modo 2/3 y enforcement de capacidades), `Authorization` (techo de capacidades, Doc 05) y `Audit`. El contrato es de **solo lectura**; la gestión de credenciales viaja por endpoints REST.

### 6.5. Endpoints REST

Expuestos mediante `MapIntegrationsEndpoints` (`this IEndpointRouteBuilder`) (Doc 01, Sección 4.1). Toda operación de escritura se audita (Sección 14); la creación y rotación devuelven el secreto **una sola vez** (Sección 3.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/integrations/credentials` | CMP Admin Full | `200` | `403` |
| `POST` | `/api/v1/integrations/credentials` | CMP Admin Full | `201` + secreto (única visualización) | `400`, `403`, `409` (ClientId duplicado) |
| `POST` | `/api/v1/integrations/credentials/{id}/rotate` | CMP Admin Full | `201` mismo ClientId + nuevo secreto (única visualización) | `403`, `404`, `409` (rotación en curso) |
| `POST` | `/api/v1/integrations/credentials/{id}/revoke` | CMP Admin Full | `200` Revoked | `403`, `404` |
| `POST` | `/api/v1/integrations/token` | Producto satélite (M2M) | `200` token M2M (10 min) | `401` (credencial inválida/expirada) |
| `GET` | `/api/v1/companies/{id}/sync-digest` | Producto satélite (M2M, capacidad `integrations.sync-digest.read`) | `200` digest / `304` | `401`, `403`, `404` |
| `GET` | `/api/v1/integrations/capabilities` | CMP Admin Full; producto (propias, M2M) | `200` | `403` |

Notas:

- La gestión de credenciales M2M es exclusiva de `CMP Admin Full` (Doc 05, Sección 3.1: aprobación de capacidades y administración de integraciones).
- Ningún endpoint devuelve `secret_hash` ni material derivado del secreto; las respuestas exponen solo metadatos de la credencial.
- `POST /api/v1/integrations/token` aplica rate limiting (Sección 25.6) y registro de intentos fallidos (detección de fuerza bruta).

### 6.6. Matriz de pruebas

**Pruebas unitarias (dominio):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Generación de secreto | 256 bits CSPRNG; codificación Base64Url; nunca persistido en claro |
| U2 | Visualización única | El secreto solo aparece en la respuesta de create/rotate; consultas posteriores no lo devuelven |
| U3 | Verificación HMAC-SHA256 con pepper | Coincidencia en tiempo constante; hash estable con el mismo pepper |
| U4 | Pepper distinto no verifica | `ValidateSecret` falla con pepper incorrecto (neutraliza exfiltración de BD) |
| U5 | Rotación abre ventana de gracia | Mismo `ClientId`; nuevo secreto `Active` de inmediato + secreto anterior en `RotatedSecretHash`; **ambos** secretos autentican |
| U6 | Vencimiento de gracia | `CredentialRotationSweeper` revoca el secreto anterior y purga `RotatedSecretHash` |
| U7 | `Revoke` durante la gracia | Revocación inmediata; la credencial antigua deja de autenticar al instante |
| U8 | `HasCapability` con capacidad no aprobada | `false`; el endpoint responde `403 capability_not_approved` |
| U9 | Capacidad revocada (`revoked_at` fijado) | `IsActive` = false; el enforcement deniega en la siguiente request |
| U10 | Credencial `Expired` | `IsUsable` = false; `401` |
| U11 | Cálculo del digest determinista | Mismo estado → mismo hash; cambio de cualquier componente → hash distinto |
| U12 | Digest con `stateEpoch` distinto | Hash y `ETag` cambian; el producto detecta divergencia |
| U13 | Serialización canónica | Colecciones desordenadas producen el mismo digest (orden canónico) |

**Pruebas de integración (Testcontainers, PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Creación de credencial M2M | `201`; secreto visible una sola vez; en BD solo `secret_hash` con pepper |
| I2 | Autenticación M2M válida (Modo 2) | `200`; auditoría con actor proceso |
| I3 | Autenticación con secreto incorrecto | `401`; intento auditado; sin revelar si el ClientId existe |
| I4 | Secreto anterior (`Rotated`) dentro de la gracia | Autentica contra el mismo `ClientId` (coexistencia de dos secretos) |
| I5 | Secreto anterior tras vencer la gracia | `401` (revocado y purgado por el sweeper) |
| I6 | Rotación sin downtime | El producto migra de secreto sin cambiar `ClientId` ni sufrir errores durante la ventana |
| I7 | Endpoint M2M sin capacidad aprobada | `403 capability_not_approved`; sin revelar catálogo |
| I8 | Cambio incompatible de capacidad sin aprobación | El enforcement deniega hasta aprobación de `CMP Admin Full` |
| I9 | Modo 3 dual válido (M2M + JWT contextual) | Operación ejecutada; auditoría con actor humano + proceso |
| I10 | Modo 3 con JWT contextual inválido | `401` aunque la credencial M2M sea válida (validación simultánea) |
| I11 | Modo 3 con `company_id` del JWT distinto del recurso | `404` (aislamiento, Doc 03, Sección 5.1) |
| I12 | `sync-digest` con digest local coincidente | `304 Not Modified`; sin payload de estado |
| I13 | `sync-digest` tras suspender la empresa por mora | Digest cambia; producto detecta drift y resincroniza |
| I14 | `sync-digest` de empresa fuera del alcance del producto | `404` (anti-enumeración) |
| I15 | Credencial consulta `sync-digest` de otro producto | `403` (el `productId` debe coincidir) |
| I16 | Rotación de pepper | Re-hash diferido; credenciales existentes siguen verificando durante la migración |
| I17 | Cambio incompatible en OpenAPI sin nueva versión | CI bloquea el merge (`validate-contracts.sh`, Doc 01, Sección 7.4) |
| I18 | Error de dominio | `application/problem+json` con `correlationId`; sin stack traces ni PII |
| I19 | `304 Not Modified` con `If-None-Match` | Sin cuerpo; latencia mínima; `ETag` = digest |
| I20 | Webhook saliente HMAC-SHA256 | Firma con timestamp, eventId, keyId, schemaVersion (Sección 11.6) |

**Criterios de aceptación generales:**

- Las pruebas de visualización única del secreto (U2, I1), verificación con pepper (U3–U4), enforcement de capacidades (U8, I6–I8), validación dual simultánea (I9–I11) y determinismo del digest (U11–U13, I13) son **bloqueantes en CI/CD** (Sección 22.3).
- Ninguna respuesta de error contiene stack traces, PII ni detalles internos; verificado en todas las pruebas de error.
- Toda operación M2M queda auditada con la credencial y el producto (Sección 14).
- Ningún secreto en claro aparece en logs, auditoría, eventos ni respuestas posteriores a la creación/rotación.

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 11.1 API REST centralizada, OpenAPI, versionado por URL | Secciones 6.1, 6.2 |
| 11.2 Autenticación de integraciones (ClientId/Secret, una sola vez, hash seguro, rotación) | Secciones 2.1, 3.1–3.3 |
| 11.3 Capacidades declaradas y aprobadas; enforcement | Secciones 2.2, 4.3.1 |
| 11.2 Operaciones M2M + contexto de usuario simultáneas | Sección 4.1 (Modo 3) |
| 11.8 Sync Digest, Push Revocation, cachés cifradas | Sección 5 |
| 11.6 Firma HMAC-SHA256 de webhooks | Sección 6.6 (I20) |
| 24.1 UUID v7 no reutilizados | Sección 6.2 |
| 24.2 Compatibilidad: múltiples versiones en transición | Sección 6.2 |
| 14 Auditoría de operaciones de integración | Secciones 4.3.1, 6.5 |
| 25.1 Gestión centralizada de secretos (pepper) | Sección 3.2 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 10 de la Sección 26 (Eventos y sincronización), desarrollado en el Documento 10.

---

**Fin de la Especificación de Arquitectura N.º 09 — CMP v0.2.1**
