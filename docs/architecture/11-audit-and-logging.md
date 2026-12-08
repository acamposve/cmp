# CMP — Auditoría Inmutable y Encadenamiento Criptográfico

**Especificación de Arquitectura N.º 11**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–10 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 11 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio e inmutabilidad criptográfica (`Cmp.Modules.Audit.Domain`)
3. Sanitización estricta anti-PII y compatibilidad con Crypto-Shredding (Secciones 14, 16.2 y 17.1)
4. Defensa en profundidad append-only y verificación de integridad
5. Auditoría de acceso al módulo y cambios de configuración (Sección 14)
6. Contrato público (`IAuditRecorder`, `IAuditQueryApi`), política de retención, endpoints REST y matriz de pruebas
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **Audit** (`Cmp.Modules.Audit`), conforme a las Secciones 14, 16.2, 17.1 y 23.6 de la constitución v0.2.1 y a los Documentos 01–10 (Aprobados). Cubre:

- El agregado `AuditEntry` y su inmutabilidad criptográfica: encadenamiento de hashes (hash chaining) con fórmula exacta, bloque génesis, serialización canónica y estrategia de `sequence_number` estrictamente consecutivo bajo alta concurrencia.
- La sanitización estricta anti-PII (`AuditPayloadSanitizer`) y la compatibilidad con **Crypto-Shredding / Anonimización por referencia** (Sección 14), que permite cumplir solicitudes de eliminación (Sección 16.2) sin tocar jamás `cmp_audit.audit_entries`.
- La defensa en profundidad append-only (permisos PostgreSQL, trigger, verificación criptográfica periódica) y la respuesta ante tampering (`SecurityIncident`).
- La auditoría de acceso al módulo, exportaciones y cambios de configuración (Sección 14).
- El contrato público transversal (`IAuditRecorder`, `IAuditQueryApi`), la política de retención por categoría, los endpoints REST y la matriz completa de pruebas.

Este documento **no** define: el DDL físico canónico (Doc 02, Aprobado), el mecanismo de Crypto-Shredding de identidad (Doc 04, Sección 2.2), ni la infraestructura de exportación genérica (Sección 23.6, común a todos los módulos).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Auditoría completa por defecto; 8 categorías; campos obligatorios por registro | 14 |
| R2 | Append-only en operaciones normales; encadenamiento criptográfico de hashes detectable por validación de cadena | 14 |
| R3 | Sin PII directa en payloads Before/After; personas referenciadas por UserId UUID v7; Crypto-Shredding sin romper la cadena | 14, 16.2 |
| R4 | No se almacenan passwords ni tokens; datos restringidos nunca en logs | 14, 17.1 |
| R5 | Los cambios de configuración de auditoría también se auditan | 14 |
| R6 | Retención configurable por categoría | 14 |
| R7 | Solo CMP Admin consulta la auditoría global; el acceso al módulo también se audita | 14 |
| R8 | Exportaciones CSV/XLSX/PDF/JSON respetan permisos y quedan auditadas | 23.6 |
| R9 | Persistencia estricta en UTC (`timestamptz`); UUID v7 no reutilizados | 23.5, 24.1 |
| R10 | Los datos restringidos se cifran con claves individuales o desacopladas (Crypto-Shredding) | 14, 17.3 |

---

## 2. Modelo de dominio e inmutabilidad criptográfica (`Cmp.Modules.Audit.Domain`)

### 2.1. Agregado `AuditEntry`

```csharp
// Cmp.Modules.Audit.Domain/AuditEntry.cs
namespace Cmp.Modules.Audit.Domain;

public enum AuditCategory
{
    Identity,        // Identidad (Doc 04)
    Users,           // Usuarios (Doc 04)
    Authorization,   // Autorización (Doc 05)
    Commercial,      // Comercial (empresas, productos, suscripciones)
    Billing,         // Facturación (Docs 07 y 08)
    Licenses,        // Licencias (Doc 07)
    Security,        // Seguridad (Sección 17)
    System           // Sistema (operación, configuración)
}

public enum AuditActorType { User, Process, System }

/// <summary>Registro de auditoría append-only con encadenamiento criptográfico (Sección 14).
/// Inmutable por diseño: ninguna propiedad tiene setter público; la única operación de
/// escritura es la inserción inicial con hash calculado. Sin PII directa (Sección 14).</summary>
public sealed class AuditEntry
{
    public Guid Id { get; }                       // UUID v7 (app, Sección 24.1)
    public long SequenceNumber { get; }           // monótono estricto, sin huecos: 1, 2, 3...
    public DateTimeOffset OccurredAt { get; }     // UTC timestamptz (Sección 23.5)
    public AuditCategory Category { get; }        // 8 categorías de la Sección 14
    public AuditActorType ActorType { get; }      // User | Process | System
    public Guid ActorId { get; }                  // UUID v7; NUNCA PII (Sección 14)
    public Guid? CompanyId { get; }               // cuando corresponda (Sección 14)
    public string Operation { get; }              // p. ej. "UserDeactivated", "InvoiceIssued"
    public string Entity { get; }                 // p. ej. "CompanyMembership"
    public Guid EntityId { get; }                 // UUID v7 de la entidad afectada
    public JsonDocument? BeforeState { get; }     // JSONB sanitizado (Sección 3)
    public JsonDocument? AfterState { get; }      // JSONB sanitizado (Sección 3)
    public AuditOrigin Origin { get; }            // IP / User-Agent / Host (Sección 14)
    public Guid? CorrelationId { get; }           // correlación OTel (Doc 09, Sección 6.3)
    public string PreviousHash { get; }           // hash del registro anterior (hex, 64 chars)
    public string EntryHash { get; }              // hash propio (hex, 64 chars, Sección 2.3)

    /// <summary>Única forma de crear una entrada: calcula EntryHash sobre la serialización
    /// canónica encadenada al PreviousHash. No existe constructor sin hash ni método de mutación.</summary>
    public static AuditEntry Create(
        AuditCategory category, AuditActorType actorType, Guid actorId,
        Guid? companyId, string operation, string entity, Guid entityId,
        JsonDocument? beforeState, JsonDocument? afterState,
        AuditOrigin origin, Guid? correlationId,
        string previousHash, TimeProvider clock) { /* ... */ }
}

public sealed record AuditOrigin(
    string? IpAddress,      // IP del cliente (dato técnico, no PII de contacto)
    string? UserAgent,      // User-Agent truncado (sin cookies ni identificadores de seguimiento)
    string Host);           // instancia que emitió el registro (API-1, Worker-2, ...)
```

Reglas del agregado:

1. **`Id` es UUID v7** generado por la aplicación (Sección 24.1); no reutilizado; conocerlo no otorga autorización.
2. **`SequenceNumber` es monótono estricto sin huecos** (1, 2, 3, …): es la columna de orden de la cadena; un hueco o duplicado es, por sí mismo, evidencia de manipulación (Sección 2.4).
3. **`ActorId` nunca es PII** (Sección 14): es el `UserId` UUID v7 del Principal de Identidad Global, el identificador del proceso M2M o un identificador de sistema; jamás un nombre, correo o teléfono.
4. **`BeforeState`/`AfterState` son JSONB sanitizado:** solo pasan por el `AuditPayloadSanitizer` (Sección 3); contienen identificadores técnicos, estados y valores de negocio no personales.
5. **`Origin`** registra el origen técnico de la operación (IP, User-Agent, Host); no incluye cabeceras de seguimiento ni datos de contacto.
6. **`PreviousHash` y `EntryHash`** materializan el encadenamiento criptográfico (Sección 2.3); son inmutables tras la inserción.

### 2.2. Tabla física `cmp_audit.audit_entries` (esquema global, Doc 02)

```text
cmp_audit.audit_entries
├── id                    uuid PRIMARY KEY            -- UUID v7
├── sequence_number       bigint NOT NULL UNIQUE      -- monótono estricto, sin huecos
├── occurred_at           timestamptz NOT NULL        -- UTC (Sección 23.5)
├── category              text NOT NULL               -- Identity|Users|Authorization|Commercial|Billing|Licenses|Security|System
├── actor_type            text NOT NULL               -- User|Process|System
├── actor_id              uuid NOT NULL               -- UUID v7, nunca PII
├── company_id            uuid NULL                   -- nullable (Sección 14)
├── operation             text NOT NULL
├── entity                text NOT NULL
├── entity_id             uuid NOT NULL
├── before_state          jsonb NULL                  -- sanitizado (Sección 3)
├── after_state           jsonb NULL                  -- sanitizado (Sección 3)
├── origin_ip             inet NULL
├── origin_user_agent     text NULL
├── origin_host           text NOT NULL
├── correlation_id        uuid NULL
├── previous_hash         char(64) NOT NULL           -- hex SHA-256 del registro anterior
├── entry_hash            char(64) NOT NULL UNIQUE    -- hex SHA-256 del bloque completo
└── CHECK (sequence_number >= 1)
```

**Particionamiento declarativo mensual (Sección 6.2):** la tabla se declara como `PARTITION BY RANGE (occurred_at)` con particiones **mensuales** (`audit_entries_2026_01`, `audit_entries_2026_02`, …), creadas con antelación por el job `AuditPartitionManager` del `CMP Worker` (crea la partición del mes siguiente y verifica la existencia de las particiones de los meses en curso y siguiente en cada arranque). El particionamiento es el mecanismo que habilita la **purga por retención sin `DELETE`** (Sección 6.2): la ventana mensual vencida se retira con `ALTER TABLE ... DETACH PARTITION`, operación DDL que no atraviesa el trigger append-only (que protege filas, no particiones) y no requiere deshabilitar jamás los triggers.

Índices de consulta (sin comprometer el append-only): `ix_audit_occurred_at`, `ix_audit_category_occurred_at`, `ix_audit_company_occurred_at`, `ix_audit_entity (entity, entity_id)`, `ix_audit_actor (actor_type, actor_id)`, `ux_audit_sequence (UNIQUE, sequence_number)`. Los índices UNIQUE sobre tabla particionada deben incluir la clave de particionamiento: `ux_audit_sequence` se define como `UNIQUE (sequence_number, occurred_at)` y `ux_audit_entry_hash` como `UNIQUE (entry_hash, occurred_at)`; la consecutividad estricta de `sequence_number` la garantiza el advisory lock (Sección 2.4) y la verifica el job de cadena (Sección 4.3).

### 2.3. Fórmula exacta de encadenamiento criptográfico (Sección 14)

Cada registro incorpora el hash del registro anterior, de modo que cualquier alteración indebida del historial es detectable validando la cadena (Sección 14). La fórmula es determinista y se calcula **en la aplicación, antes del INSERT**:

$$\text{EntryHash}_n = \text{SHA-256}\big(\text{PreviousHash}_n \parallel \text{CanonicalSerialize}(\text{Entry}_n)\big)$$

**Bloque génesis:** el primer registro de la tabla (`sequence_number = 1`) usa como `PreviousHash` el valor fijo:

```text
GenesisHash = SHA-256("CMP-AUDIT-CHAIN-v1-GENESIS") 
            = 64 caracteres hexadecimales fijados por esta especificación
```

El literal exacto del génesis se fija en el despliegue inicial (migración inicial de `cmp_audit`) y se documenta en el runbook operativo; su única propiedad exigida es ser **constante y conocido**, para que la verificación de la cadena tenga punto de partida determinista.

**Serialización canónica (`CanonicalSerialize`):** el bloque se serializa de forma determinista para que el mismo `AuditEntry` produzca siempre exactamente los mismos bytes:

```text
CanonicalSerialize(Entry_n) = JSON con:
  - Propiedades en orden lexicográfico fijo:
    actorId, actorType, afterState, beforeState, category, companyId,
    correlationId, entity, entityId, id, occurredAt, operation,
    originIpAddress, originUserAgent, originHost, sequenceNumber
  - occurredAt en ISO 8601 UTC con precisión de milisegundos ("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")
  - JSONB Before/After serializados con claves ordenadas lexicográficamente y sin espacios
  - null explícito para campos ausentes (companyId, correlationId, beforeState, afterState)
  - UTF-8 sin BOM; sin propiedades adicionales ni metadatos de transporte
```

```csharp
// Cmp.Modules.Audit.Domain/AuditChain.cs
public static class AuditChain
{
    public const string GenesisHash =
        "a3f1c2..."; // SHA-256("CMP-AUDIT-CHAIN-v1-GENESIS"), fijado en el despliegue

    /// <summary>Calcula el hash encadenado de un bloque (Sección 14):
    /// EntryHash_n = SHA-256(PreviousHash_n || CanonicalSerialize(Entry_n)).</summary>
    public static string ComputeEntryHash(string previousHash, AuditEntry entry)
    {
        var canonical = CanonicalJson.Serialize(entry);          // determinista (Sección 2.3)
        var block = string.Concat(previousHash, canonical);      // concatenación de bytes UTF-8
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(block)))
                      .ToLowerInvariant();
    }
}
```

Reglas del encadenamiento:

1. **`PreviousHash_n = EntryHash_{n-1}`** para todo `n > 1`; para `n = 1`, `PreviousHash_1 = GenesisHash`. Alterar cualquier registro rompe **todas** las cadenas posteriores: la manipulación es detectable desde el primer bloque modificado.
2. **Serialización canónica obligatoria:** el hash se calcula sobre la representación canónica (claves ordenadas, formato fijo de timestamps, UTF-8), nunca sobre la representación de memoria ni sobre el JSONB tal cual lo devuelve PostgreSQL (cuyo orden de claves puede variar).
3. **El hash cubre todo el registro:** id, secuencia, timestamp, categoría, actor, empresa, operación, entidad, before/after, origen y correlación. Cualquier edición de cualquier campo invalida el hash.
4. **`EntryHash` es UNIQUE** en la tabla: dos registros idénticos serían un defecto (la secuencia distingue todo par de registros).

### 2.4. Estrategia de secuencia estricta sin condiciones de carrera

`sequence_number` debe ser estrictamente consecutivo (1, 2, 3…) incluso con inserciones concurrentes desde la API y el Worker. La estrategia es un **bloqueo serializado ligero en la inserción** mediante `pg_advisory_xact_lock` sobre una clave fija del módulo Audit, dentro de la misma transacción que inserta el registro:

```sql
-- Cmp.Modules.Audit.Infrastructure/AuditEntryRepository.cs (patrón de inserción)
-- La transacción de negocio (o la unidad de trabajo del batcher) toma el advisory lock
-- de auditoría; solo un escritor a la vez calcula previous_hash y asigna sequence_number.
BEGIN;

SELECT pg_advisory_xact_lock(hashtext('cmp_audit.audit_entries'));

INSERT INTO cmp_audit.audit_entries (
    id, sequence_number, occurred_at, category, actor_type, actor_id,
    company_id, operation, entity, entity_id, before_state, after_state,
    origin_ip, origin_user_agent, origin_host, correlation_id,
    previous_hash, entry_hash)
VALUES (
    @id, 
    (SELECT COALESCE(MAX(sequence_number), 0) + 1 FROM cmp_audit.audit_entries),
    @occurred_at, @category, @actor_type, @actor_id, @company_id,
    @operation, @entity, @entity_id, @before_state, @after_state,
    @origin_ip, @origin_user_agent, @origin_host, @correlation_id,
    (SELECT entry_hash FROM cmp_audit.audit_entries 
      ORDER BY sequence_number DESC LIMIT 1),   -- génesis si la tabla está vacía
    @entry_hash);                                -- calculado en app sobre la serialización canónica

COMMIT;
```

Reglas de concurrencia:

1. **`pg_advisory_xact_lock`** (lock de transacción, liberado automáticamente al commit/rollback) serializa las inserciones: bajo alta concurrencia, los escritores esperan su turno en cola FIFO; la ventana de lock es de microsegundos (un `SELECT MAX` + un `INSERT`).
2. **Sin huecos ni duplicados:** la combinación de lock serializado + `UNIQUE(sequence_number)` + verificación periódica de la cadena (Sección 4.3) garantiza consecutividad estricta; un intento de inserción con secuencia duplicada falla por la restricción UNIQUE.
3. **Batcher opcional para alto volumen:** los módulos pueden encolar entradas en un `AuditBatcher` en memoria que las persiste en lotes dentro de una única transacción con el advisory lock, reduciendo la contención; la entrega es at-least-once y el orden lo restaura el `sequence_number`. La pérdida de un batch por caída del proceso se acepta solo para categorías operativas no críticas; `Security` y `Billing` se escriben **síncronamente** en la transacción de negocio (Sección 5.1).
4. **El hash se calcula con el `previous_hash` leído dentro del lock:** nunca con un valor cacheado fuera de la transacción, para evitar encadenar sobre un predecessor obsoleto.
5. **RLS no aplica a la escritura:** `cmp_audit.audit_entries` es tabla global (Doc 02, Sección 3.10); el rol de aplicación tiene `INSERT` y `SELECT` (Sección 4.1), y el rol del Worker `INSERT`, `SELECT` y las operaciones de purga controlada (Sección 6.2).

---

## 3. Sanitización estricta anti-PII y compatibilidad con Crypto-Shredding (Secciones 14, 16.2 y 17.1)

### 3.1. Filtro obligatorio `AuditPayloadSanitizer`

Ningún valor llega a `before_state`/`after_state` sin pasar por el sanitizador obligatorio del módulo. El sanitizador se ejecuta **antes de calcular el hash** (el hash cubre el estado ya sanitizado, por lo que la sanitización es parte del contrato del bloque, no un post-proceso):

```csharp
// Cmp.Modules.Audit.Domain/AuditPayloadSanitizer.cs
namespace Cmp.Modules.Audit.Domain;

/// <summary>Sanitizador obligatorio de payloads de auditoría (Secciones 14 y 17.1).
/// Valida que BeforeState/AfterState no contengan PII directa ni datos restringidos
/// ANTES de calcular el hash y persistir. Fail-closed: ante duda, rechaza.</summary>
public sealed class AuditPayloadSanitizer
{
    /// <summary>Claves de campo prohibidas (case-insensitive, en cualquier nivel del JSON):
    /// datos restringidos (Sección 17.1) que jamás se persisten ni se enmascaran.</summary>
    private static readonly string[] ForbiddenKeys =
    [
        "password", "passwordHash", "currentPassword", "newPassword",
        "secret", "clientSecret", "secretHash", "rotatedSecretHash",
        "apiKey", "apiToken", "hmacSecret", "pepper",
        "token", "accessToken", "refreshToken", "idToken", "jwt",
        "privateKey", "privateKey", "sessionHash", "sessionToken",
        "refreshToken", "authorization", "cookie", "setCookie",
        "connectionString", "apiKeyHash", "leaseSignature"
    ];

    /// <summary>Patrones de PII directa (Sección 14): correos, teléfonos, nombres de persona,
    /// direcciones. Las personas se referencian SOLO por UserId UUID v7.</summary>
    private static readonly string[] PiiKeyPatterns =
    [
        "^email$", "^e-?mail.*", ".*Email$", "^phone.*", ".*Phone$", ".*Mobile$",
        "^(firstName|lastName|fullName|displayName|name)$", ".*Name$",
        "^address.*", ".*Address$", "^birthDate$", "^nationalId.*", "^taxId.*"
    ];

    /// <summary>Valida y normaliza el estado para persistir. Lanza AuditPiiViolationException
    /// ante cualquier campo prohibido (el comando origen se rechaza: defecto de código, no de dato).</summary>
    public JsonDocument Sanitize(JsonDocument? state, string fieldName)
    {
        // 1. Recorre el árbol JSON (recursivo, incluye arrays y objetos anidados).
        // 2. Clave prohibida (datos restringidos, Sección 17.1) → AuditPiiViolationException:
        //    en desarrollo el test falla; en producción se bloquea la escritura y se alerta.
        // 3. Clave con patrón PII → AuditPiiViolationException (nunca se persiste en claro).
        // 4. Valor escalar con forma de correo/teléfono en claves no declaradas → rechazo.
        // 5. Valores permitidos: UUIDs, enums, timestamps, contadores enteros, estados, IDs técnicos.
        //    Texto libre solo en campos allow-list explícitos (p. ej. "reason" administrativo).
        // ...
    }
}

/// <summary>Excepción de violación: bloquea la escritura y dispara alerta (Sección 17.1:
/// los datos restringidos nunca aparecen en logs; el error se registra sin el valor).</summary>
public sealed class AuditPiiViolationException(string fieldName, string keyPath)
    : InvalidOperationException(
        $"Audit payload violation in {fieldName}: prohibited field '{keyPath}'. " +
        "The entry was NOT persisted. Fix the caller to exclude this field.");
```

Reglas del sanitizador:

1. **Fail-closed:** ante cualquier campo prohibido o patrón PII, la entrada **no se persiste** y se lanza `AuditPiiViolationException`; el comando de negocio origen falla (defecto de código que el pipeline corrige). En desarrollo el comportamiento es idéntico (enmascarar ocultaría el defecto); en producción, además del fallo del comando, se emite **alerta** al canal de seguridad (Sección 19.3) con la clave infractora y el módulo origen, sin el valor.
2. **Datos restringidos jamás se enmascaran para persistirse** (Sección 17.1: "los datos restringidos nunca aparecerán en logs"): contraseñas, secretos M2M, tokens JWT, claves privadas y hashes de sesión no se registran ni enmascarados; simplemente no pueden entrar.
3. **La PII directa se rechaza, no se enmascara:** un `email` en Before/After es un defecto bloqueante; la persona se referencia por `ActorId`/`EntityId` UUID v7 (Sección 14).
4. **Texto libre controlado:** los campos de motivo (`reason`) son enumeraciones o texto administrativo controlado; el sanitizador rechaza valores con forma de correo, teléfono o UUID de identidad humana en claves no permitidas.
5. **Verificación en CI:** las pruebas de contrato (Sección 6.4) incluyen casos de PII y secretos que deben fallar; el sanitizador se prueba contra un corpus de payloads reales anonimizados.

### 3.2. Compatibilidad con Crypto-Shredding (Secciones 14 y 16.2)

La Sección 14 define **Crypto-Shredding / Anonimización por referencia**: los datos personales identificables residen **exclusivamente** en las tablas de identidad/perfil (`cmp_identity`), cifrados con claves individuales o desacopladas (Doc 04, Sección 2.2). La auditoría nunca los contiene:

```mermaid
flowchart LR
    subgraph cmp_identity["cmp_identity (Doc 04)"]
        U["global_users<br/>email, nombre, perfil<br/>cifrados con clave individual"]
        K["identity_keys<br/>clave individual por usuario<br/>(Crypto-Shredding)"]
    end
    subgraph cmp_audit["cmp_audit.audit_entries"]
        A["AuditEntry<br/>actor_id = UserId UUID v7<br/>entity_id = UUID v7<br/>SIN PII, cadena de hashes intacta"]
    end
    U -->|"referencia por UUID v7"| A
    K -->|"destrucción de clave = borrado criptográfico<br/>(Sección 16.2, Doc 04)"| X["PII irrecuperable"]
    A -->|"NUNCA se modifica:<br/>0 registros tocados, 100% de la cadena intacta"| V["Verificación de cadena<br/>siempre en verde"]
```

Mecánica de la compatibilidad:

1. **Referencia exclusiva por identificador técnico:** `ActorId` y `EntityId` son UUID v7 (Sección 24.1); los payloads Before/After solo contienen identificadores, estados y valores de negocio. La PII vive únicamente en `cmp_identity`, cifrada con claves individuales (Doc 04, Sección 2.2).
2. **Crypto-Shredding sin tocar la auditoría:** al ejecutarse una solicitud de eliminación (Sección 16.2), el mecanismo destruye la clave individual del usuario en `cmp_identity` (Doc 04, Sección 2.2). `cmp_audit.audit_entries` **no se modifica**: los registros conservan el UUID v7 (ya no resoluble a datos personales) y su `EntryHash` sigue siendo válido.
3. **La cadena permanece 100 % intacta:** como no se edita ni elimina ningún registro de auditoría, la verificación de la cadena (Sección 4.3) no detecta ninguna anomalía: el Crypto-Shredding es **invisible para la cadena** por diseño. La Sección 16.2 lo exige explícitamente: las solicitudes de eliminación se cumplen "sin modificar ni romper el encadenamiento criptográfico de hashes de la auditoría".
4. **Anonimización por referencia:** tras el shredding, la auditoría muestra "el usuario X (UUID v7) hizo Y" sin posibilidad de re-identificación: exactamente la semántica exigida por la Sección 14.
5. **Corolario de diseño:** cualquier campo que pudiera re-identificar (correo en `operation`, nombre en `before_state`) está prohibido por el sanitizador (Sección 3.1); la auditoría es, por construcción, compatible con el derecho al borrado.

---

## 4. Defensa en profundidad append-only y verificación de integridad

La inmutabilidad del historial (Sección 14: "append-only en operaciones normales") se defiende en **tres capas independientes**: permisos de base de datos, trigger de base de datos y verificación criptográfica periódica. Ninguna capa confía en las demás.

### 4.1. Capa 1 — Permisos PostgreSQL (INSERT únicamente)

```sql
-- Roles de aplicación: solo INSERT y SELECT (Doc 01, Sección 5.6)
REVOKE UPDATE, DELETE, TRUNCATE ON cmp_audit.audit_entries FROM cmp_app, cmp_worker;
GRANT  INSERT, SELECT ON cmp_audit.audit_entries TO cmp_app, cmp_worker;

-- Ni el propietario del esquema de aplicación ni los roles de servicio pueden mutar:
ALTER DEFAULT PRIVILEGES IN SCHEMA cmp_audit REVOKE ALL ON TABLES FROM PUBLIC;
```

- El rol de aplicación (`cmp_app`) y el del Worker (`cmp_worker`) **no poseen** los privilegios `UPDATE`, `DELETE` ni `TRUNCATE` sobre `cmp_audit.audit_entries`: la mutación vía SQL es imposible para la aplicación, incluso comprometida.
- La purga por retención (Sección 6.2) no usa `DELETE` sobre `audit_entries`: usa `DETACH PARTITION` sobre la partición mensual vencida (Sección 2.2), operación DDL ejecutada por el rol del Worker con procedimiento dedicado y auditado.

### 4.2. Capa 2 — Trigger `BEFORE UPDATE OR DELETE`

```sql
-- Cmp.Modules.Audit.Infrastructure/Migrations/xxx_AuditAppendOnlyTrigger.sql
CREATE OR REPLACE FUNCTION cmp_audit.forbid_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'cmp_audit.audit_entries es append-only: % bloqueado en id %',
        TG_OP, OLD.id
        USING ERRCODE = 'raise_exception';
END;
$$;

CREATE TRIGGER trg_audit_entries_append_only
    BEFORE UPDATE OR DELETE ON cmp_audit.audit_entries
    FOR EACH ROW EXECUTE FUNCTION cmp_audit.forbid_mutation();

-- TRUNCATE también bloqueado:
CREATE TRIGGER trg_audit_entries_no_truncate
    BEFORE TRUNCATE ON cmp_audit.audit_entries
    FOR EACH STATEMENT EXECUTE FUNCTION cmp_audit.forbid_mutation();
```

El trigger es la segunda barrera: aunque un rol adquiriera el privilegio (error de configuración o escalada), cualquier `UPDATE`, `DELETE` o `TRUNCATE` sobre la tabla aborta con excepción. La excepción se registra como evento de seguridad (Sección 4.3).

### 4.3. Capa 3 — Verificación criptográfica periódica

La tercera capa **detecta** lo que las dos primeras **impiden**: un tampering realizado por fuera de los caminos normales (acceso directo a la BD, restauración maliciosa de respaldo, edición como superusuario).

**`AuditChainVerificationJob` (CMP Worker):**

```csharp
// Cmp.Modules.Audit.Infrastructure/AuditChainVerificationJob.cs
public sealed class AuditChainVerificationJob(
    TenantDbConnectionFactory connectionFactory,
    ISecurityIncidentRecorder incidents,
    ILogger<AuditChainVerificationJob> logger)
{
    /// <summary>Recorre la cadena completa (o la ventana incremental desde el último
    /// checkpoint) validando: (a) consecutividad estricta de sequence_number,
    /// (b) PreviousHash_n == EntryHash_{n-1}, (c) EntryHash_n == SHA-256(PreviousHash_n || 
    /// CanonicalSerialize(Entry_n)) recalculado. Ante hash roto o salto de secuencia,
    /// dispara SecurityIncident crítico (Sección 17) y detiene la verificación en el punto
    /// exacto del primer bloque inválido.</summary>
    public async Task VerifyAsync(CancellationToken ct)
    {
        // 1. Checkpoint: último sequence_number verificado en verde (tabla cmp_audit.chain_checkpoints).
        // 2. Recorrer desde checkpoint + 1 hasta MAX(sequence_number) en ventanas de 10.000 bloques.
        // 3. Por cada bloque: recalcular EntryHash con la serialización canónica y comparar.
        // 4. Al primer desvío: registrar SecurityIncident (severity=Critical) con
        //    sequence_number, id y tipo de rotura (hash mismatch | sequence gap | genesis mismatch),
        //    notificar a CMP Admin (Sección 15.1) y detener la ventana.
        // 5. En verde: avanzar el checkpoint (anclaje de hash, Sección 6.2).
    }
}
```

**Script de verificación fuera de banda `verify-audit-chain.ps1`:**

```powershell
# scripts/verify-audit-chain.ps1 — verificación independiente del proceso CMP (Sección 19.3)
# Recorre cmp_audit.audit_entries desde el génesis (o desde --from-sequence) recalculando
# cada EntryHash con la serialización canónica del Documento 11, Sección 2.3.
# Parámetros: -ConnectionString, -FromSequence, -ToSequence, -FailOnGap, -OutputReport <ruta>
# Salida: informe con estado por ventana, primer bloque inválido (si existe) y código de salida
#         distinto de cero ante cualquier rotura (integrable en CI/CD y en el runbook de incidentes).
```

Reglas de la verificación:

1. **Frecuencia:** verificación incremental cada 6 h (ventana desde el último checkpoint) y verificación completa semanal; ambas ejecutan en el `CMP Worker` fuera del horario de mayor carga.
2. **`SecurityIncident` crítico:** hash roto, salto de secuencia o génesis inconsistente genera un incidente de seguridad de severidad crítica (Sección 17): notificación inmediata a CMP Admin (Sección 15.1), registro en `Security` con la evidencia (secuencia, hashes esperado/observado) y bloqueo de la purga por retención hasta resolución (Sección 6.2).
3. **El verificador es independiente del escritor:** corre en el Worker con rol propio, y el script PowerShell corre fuera de la aplicación (conexión directa de solo lectura), de modo que un compromiso del código de escritura no compromete la detección.
4. **El script y el job usan la misma serialización canónica** (Sección 2.3); cualquier divergencia de implementación se detecta en CI con vectores de prueba fijos (Sección 6.3, U9).

---

## 5. Auditoría de acceso al módulo y cambios de configuración (Sección 14)

La Sección 14 exige: "El acceso al módulo también será auditado" y "los cambios de configuración de auditoría también serán auditados". El módulo Audit se audita **a sí mismo**: toda operación de consulta, exportación o configuración genera su propio registro en `cmp_audit.audit_entries` (categoría `Security` o `System`), con el mismo encadenamiento criptográfico.

| Operación sobre el módulo | Registro autogenerado (categoría) |
|---|---|
| Consulta global de entradas (`GET /api/v1/audit/entries`) | `AuditAccessPerformed`, categoría `Security` (filtros aplicados, sin resultados) |
| Exportación CSV/XLSX/PDF/JSON (Sección 23.6) | `AuditExportPerformed`, categoría `Security` (formato, filtros, cantidad de registros) |
| Uso de `app.bypass_rls = 'on'` (Doc 03, Sección 4.3) | `RlsBypassUsed`, categoría `Security` (sesión, host, justificación) |
| Cambio de política de retención por categoría | `RetentionPolicyChanged`, categoría `System` (before/after de la política) |
| Verificación de cadena (manual o programada) | `ChainVerificationExecuted`, categoría `System` (resultado, ventana verificada) |
| Reprocesamiento/descarte en Dead Letter de eventos (Doc 10) | Categoría `Security` (actor, motivo, eventId) |

Reglas de auto-auditoría:

1. **Toda consulta global genera registro** (Sección 14): actor, filtros aplicados, rango temporal consultado y cantidad de resultados. El contenido consultado no se registra (evita recursión infinita); se registra el acceso.
2. **Las exportaciones (Sección 23.6) se auditan** con formato, filtros y volumen; solo CMP Admin puede exportar (Sección 14) y la exportación respeta los permisos de acceso.
3. **El uso de `app.bypass_rls = 'on'`** (Doc 03, Sección 4.3) genera registro automático en la misma transacción: actor, host, sesión y justificación declarada. Es una de las señales de la detección de amenazas (Sección 19.3).
4. **Los cambios de configuración de auditoría** (políticas de retención, activación/desactivación de categorías) se auditan con Before/After de la configuración (Sección 14).
5. **Sin recursión infinita:** los registros de auto-auditoría no generan a su vez nuevos registros (regla explícita del sanitizador y del recorder).

---

## 6. Contrato público (`IAuditRecorder`, `IAuditQueryApi`), política de retención, endpoints REST y matriz de pruebas

### 6.1. Contrato público transversal

```csharp
// Cmp.Modules.Audit.PublicApi/IAuditRecorder.cs
namespace Cmp.Modules.Audit.PublicApi;

/// <summary>Puerto transversal de escritura de auditoría (Doc 01, Sección 4.4), consumido
/// por los 16 módulos. La escritura es síncrona y transaccional para las categorías
/// Security y Billing (misma transacción de negocio); el resto puede usar el batcher
/// (Sección 2.4). El sanitizador (Sección 3.1) se aplica siempre antes de persistir.</summary>
public interface IAuditRecorder
{
    /// <summary>Registra una entrada de auditoría con encadenamiento criptográfico.
    /// Lanza AuditPiiViolationException si el payload contiene PII o datos restringidos.</summary>
    Task RecordAsync(AuditEntryDraft draft, CancellationToken ct = default);
}

public sealed record AuditEntryDraft(
    AuditCategory Category,
    AuditActorType ActorType,
    Guid ActorId,
    Guid? CompanyId,
    string Operation,
    string Entity,
    Guid EntityId,
    JsonDocument? BeforeState,   // será sanitizado (Sección 3.1)
    JsonDocument? AfterState,    // será sanitizado (Sección 3.1)
    AuditOrigin Origin,
    Guid? CorrelationId);

// Cmp.Modules.Audit.PublicApi/IAuditQueryApi.cs
/// <summary>Contrato de consulta de auditoría, exclusivo de CMP Admin (Sección 14).
/// Consumido por el dashboard (Sección 15.2) y el pipeline de administración.
/// Toda invocación genera su propio registro de auditoría (Sección 5).</summary>
public interface IAuditQueryApi
{
    /// <summary>Consulta paginada con filtros (categoría, actor, empresa, entidad, rango temporal).</summary>
    Task<AuditQueryResult> QueryAsync(AuditQueryFilter filter, CancellationToken ct = default);

    /// <summary>Verifica la integridad de la cadena en una ventana y devuelve el resultado.</summary>
    Task<ChainVerificationResult> VerifyChainAsync(long fromSequence, long? toSequence, CancellationToken ct = default);

    /// <summary>Políticas de retención vigentes por categoría.</summary>
    Task<IReadOnlyList<RetentionPolicyDto>> GetRetentionPoliciesAsync(CancellationToken ct = default);
}
```

Reglas de los contratos:

1. **`IAuditRecorder` es transversal:** los 16 módulos lo consumen vía `Cmp.BuildingBlocks` (Doc 01, Sección 4.4); ninguna referencia directa a `Cmp.Modules.Audit.Infrastructure` desde otros módulos (verificado por pruebas de arquitectura, Doc 01, Sección 4.5).
2. **`IAuditQueryApi` es exclusivo de CMP Admin** (Sección 14: "solamente CMP Admin podrá consultar la auditoría global"); los endpoints REST lo refuerzan con autorización explícita.
3. **El recorder no expone mutación:** no existe método de actualización ni eliminación; la única operación es `RecordAsync` (append-only por contrato).
4. **La auto-auditoría de consultas** (Sección 5) ocurre dentro de `IAuditQueryApi`, no en los consumidores.

### 6.2. Política de retención por categoría (Sección 14)

La retención es **configurable por categoría** (Sección 14). Valores iniciales propuestos (ajustables por CMP Admin, auditados):

| Categoría | Retención inicial | Justificación |
|---|---|---|
| `Billing` | 10 años | Conservación prolongada: obligaciones fiscales y comerciales (Docs 07 y 08) |
| `Security` | 5 años | Investigación de incidentes y cumplimiento (Sección 17) |
| `Commercial` | 5 años | Historial comercial de empresas y suscripciones |
| `Licenses` | 5 años | Trazabilidad de cobertura y activaciones |
| `Identity` | 3 años | Operativa de identidad; la PII vive en `cmp_identity` (Crypto-Shredding) |
| `Users` | 3 años | Operativa de usuarios |
| `Authorization` | 3 años | Cambios de roles y permisos |
| `System` | 1 año | Operativa del sistema |

Reglas de retención y purga:

1. **Purga por `DETACH PARTITION`, jamás `DELETE`:** la purga de registros vencidos se ejecuta **exclusivamente** mediante `ALTER TABLE cmp_audit.audit_entries DETACH PARTITION audit_entries_<yyyy>_<mm>` sobre la partición mensual vencida (Sección 2.2). **Jamás se ejecuta `DELETE` sobre `audit_entries` ni se deshabilitan los triggers append-only** (Sección 4.2): el `DETACH PARTITION` es una operación DDL sobre la partición completa que no atraviesa los triggers de fila y no requiere tocarlos. La purga **solo** procede cuando: (a) la verificación de la cadena de la partición a purgar está **en verde** (Sección 4.3), y (b) se ha **anclado el checkpoint de hash**: el `EntryHash` del último bloque de la partición se persiste en `cmp_audit.chain_checkpoints` (con su `sequence_number` y timestamp) antes del `DETACH`.
2. **Anclaje de checkpoint:** el checkpoint permite verificar la continuidad de la cadena incluso después de purgar: el primer bloque vivo debe encadenar contra el hash anclado del último bloque purgado. La verificación completa incluye validar que `PreviousHash` del primer registro vigente coincide con el checkpoint.
3. **Archivo de retención:** la partición desprendida se exporta a almacenamiento inmutable (WORM/objeto con retención legal, Doc 01, Sección 3.1) con su ventana de cadena verificada; la purga es una operación del Worker, auditada (categoría `System`) y **bloqueada** si existe un `SecurityIncident` de cadena abierto (Sección 4.3).
4. **Cambios de política auditados:** modificar una retención genera `RetentionPolicyChanged` con Before/After (Sección 5); la retención nunca puede fijarse por debajo del mínimo legal aplicable (Sección 25.5).
5. **La purga no rompe la cadena verificable:** los bloques purgados permanecen verificables por el checkpoint anclado; la cadena activa continúa sin solución de continuidad.

### 6.3. Endpoints REST

Expuestos mediante `MapAuditEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.Audit.Infrastructure` (Doc 01, Sección 4.1). Todos requieren rol **CMP Admin** (Sección 14) y generan auto-auditoría (Sección 5).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/audit/entries` | CMP Admin | `200` consulta paginada (filtros: categoría, actor, empresa, entidad, rango temporal) | `403` |
| `GET` | `/api/v1/audit/entries/{id}` | CMP Admin | `200` entrada individual | `403`, `404` |
| `POST` | `/api/v1/audit/verify-chain` | CMP Admin | `200` resultado de verificación (ventana, estado, checkpoint) | `403` |
| `GET` | `/api/v1/audit/chain-status` | CMP Admin | `200` estado del último checkpoint y resultado de la última verificación | `403` |
| `GET` | `/api/v1/audit/retention-policies` | CMP Admin | `200` políticas por categoría | `403` |
| `PUT` | `/api/v1/audit/retention-policies/{category}` | CMP Admin Full | `200` política actualizada (auditada) | `400`, `403` |
| `POST` | `/api/v1/audit/export` | CMP Admin | `200` exportación CSV/XLSX/PDF/JSON (Sección 23.6, auditada) | `400`, `403` |

Notas:

- Ningún endpoint expone PII (no la hay) ni datos restringidos; los payloads Before/After se devuelven tal cual fueron sanitizados al persistir.
- La exportación (Sección 23.6) admite los cuatro formatos, respeta los permisos de acceso y genera `AuditExportPerformed` (Sección 5).
- `POST /api/v1/audit/verify-chain` permite verificación bajo demanda (runbook de incidentes); el resultado se audita.

### 6.4. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Cálculo de hash determinista | Misma entrada → mismo `EntryHash`; un byte distinto en cualquier campo → hash distinto |
| U2 | Serialización canónica estable | Claves ordenadas, timestamps con formato fijo, null explícito; misma salida en cualquier plataforma |
| U3 | Génesis | `sequence_number = 1` usa `GenesisHash` como `PreviousHash` |
| U4 | Encadenamiento | `PreviousHash_n == EntryHash_{n-1}` para toda la cadena generada |
| U5 | Sanitizador: password en AfterState | `AuditPiiViolationException`; entrada NO persistida; comando origen falla |
| U6 | Sanitizador: secreto M2M / token JWT / clave privada | Rechazo; el valor jamás aparece en logs ni en la excepción |
| U7 | Sanitizador: PII directa (email, teléfono, nombre) | Rechazo; la persona solo se referencia por UUID v7 |
| U8 | Sanitizador: campos permitidos | UUIDs, enums, timestamps, contadores enteros y estados pasan sin alteración |
| U9 | Vectores de prueba fijos | Conjunto de bloques con hash esperado precalculado; job y script producen el mismo resultado |
| U10 | `AuditEntry` inmutable | Sin setters públicos; la única operación es `Create` con hash calculado |
| U11 | Retención: política por categoría | Cada categoría aplica su retención; cambio de política genera registro `RetentionPolicyChanged` |
| U12 | Purga condicionada | La purga se bloquea si la ventana no está verificada o hay incidente abierto |

**Pruebas de integración (Testcontainers, PostgreSQL real):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Tampering en BD (UPDATE directo como superusuario) | El trigger aborta la mutación; la excepción queda registrada |
| I2 | Tampering simulado (edición de `after_state` bypassing trigger) | `AuditChainVerificationJob` detecta hash mismatch y dispara `SecurityIncident` crítico |
| I3 | Salto de secuencia simulado (fila eliminada con trigger deshabilitado) | Detección de `sequence gap`; incidente crítico; purga bloqueada |
| I4 | Concurrencia de `sequence_number` | N escritores concurrentes (API + Worker) producen secuencia estrictamente consecutiva, sin huecos ni duplicados |
| I5 | Advisory lock bajo carga | Throughput de inserción sostenido; sin deadlocks; ventana de lock en microsegundos |
| I6 | Bloqueo de PII/secretos end-to-end | Payload con email/password → `AuditPiiViolationException`; entrada no persistida; alerta emitida |
| I7 | Sanitización antes del hash | El hash cubre el estado sanitizado; modificar el JSONB post-inserción rompe la verificación |
| I8 | Permisos append-only | `UPDATE`/`DELETE`/`TRUNCATE` con rol de app/Worker → permiso denegado |
| I9 | Crypto-Shredding de un usuario | Clave individual destruida en `cmp_identity`; `audit_entries` intacto; verificación de cadena en verde |
| I10 | Consulta global auditada | `GET /api/v1/audit/entries` genera registro `AuditAccessPerformed` con filtros |
| I11 | Exportación auditada | Export CSV/XLSX/PDF/JSON genera registro con formato, filtros y volumen |
| I12 | Uso de `app.bypass_rls = 'on'` | Registro `RlsBypassUsed` en la misma transacción (Doc 03, Sección 4.3) |
| I13 | Cambio de política de retención | Before/After auditado; solo CMP Admin Full autorizado |
| I14 | Purga tras verificación en verde | Checkpoint anclado; archivo exportado; cadena activa continúa contra el checkpoint |
| I15 | Purga bloqueada por incidente abierto | Con `SecurityIncident` de cadena abierto, la purga no procede |
| I16 | Verificación incremental y completa | Checkpoint avanza solo en verde; ventana con rotura se detiene en el primer bloque inválido |
| I17 | Script `verify-audit-chain.ps1` | Código de salida ≠ 0 ante tampering; informe generado; mismo resultado que el job |
| I18 | Solo CMP Admin consulta | Otros roles → `403`; el acceso queda auditado (Sección 14) |
| I19 | Exportación respeta permisos y se audita | Formatos 23.6; registro con formato, filtros y volumen |
| I20 | Sin PII en ningún registro | Barrido de la tabla: ningún campo contiene PII directa ni datos restringidos (Sección 14) |

**Criterios de aceptación generales:**

- Las pruebas de encadenamiento (U1–U4, U9), concurrencia de secuencia (I4), tampering (I1–I3), bloqueo de PII/secretos (U5–U8, I7) y auto-auditoría (I10–I11) son **bloqueantes en CI/CD** (Sección 22.3).
- Ningún registro contiene PII directa ni datos restringidos (Secciones 14 y 17.1); verificado por barrido automático (I20).
- Toda mutación de la tabla es imposible por permisos y trigger, y detectable por verificación criptográfica; la detección dispara `SecurityIncident` crítico con notificación a CMP Admin.
- El Crypto-Shredding (Sección 16.2) se ejecuta sin tocar `cmp_audit.audit_entries`; la cadena permanece 100 % verificable.

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 14 Auditoría completa por defecto; 8 categorías; campos por registro | Secciones 2.1, 2.2 |
| 14 Append-only + encadenamiento criptográfico de hashes | Secciones 2.3, 2.4, 4 |
| 14 Sin PII directa; referencia por UserId UUID v7 | Secciones 3.1, 3.2 |
| 14 Crypto-Shredding / Anonimización por referencia sin romper la cadena | Sección 3.2 |
| 14 Sin passwords ni tokens; datos restringidos nunca en logs | Sección 3.1 |
| 14 Cambios de configuración de auditoría auditados | Sección 5 |
| 14 Retención configurable por categoría | Sección 6.2 |
| 14 Solo CMP Admin consulta; acceso al módulo auditado | Secciones 5, 6.3 |
| 16.2 Eliminación/anonimización sin romper el encadenamiento | Sección 3.2 |
| 17.1 Datos restringidos nunca en logs; clasificación | Sección 3.1 |
| 19.3 Detección de amenazas; verificación fuera de banda | Secciones 4.3, 5 |
| 23.5 UTC estricto (`occurred_at` `timestamptz`) | Sección 2.1 |
| 23.6 Exportaciones CSV/XLSX/PDF/JSON auditadas | Secciones 5, 6.3 |
| 24.1 UUID v7 no reutilizados | Sección 2.1 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 12 de la Sección 26 (Documentos), desarrollado en el Documento 12.

---

**Fin de la Especificación de Arquitectura N.º 11 — CMP v0.2.1**
