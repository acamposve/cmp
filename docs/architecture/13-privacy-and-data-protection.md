# CMP — Privacidad y Protección de Datos

**Especificación de Arquitectura N.º 13**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–12 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 13 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio de consentimientos y derechos ARCO/GDPR (`Cmp.Modules.Privacy.Domain`)
3. Flujo de atención de solicitudes de titulares y roles autorizados (Secciones 16.1 y 16.3)
4. Ejecución técnica de eliminación y anonimización — Crypto-Shredding y respaldos (Secciones 14, 16.2 y 25.5)
5. Contrato público (`IPrivacyApi`), endpoints REST y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **Privacy** (`Cmp.Modules.Privacy`), conforme a las Secciones 6.8, 13.6, 14, 16 y 25.5 de la constitución v0.2.1 y a los Documentos 01–12 (Aprobados). Cubre:

- El agregado `ConsentRecord` con inmutabilidad histórica (Sección 16.2) y el agregado `DataSubjectRequest` con su ciclo de vida (Sección 16.1).
- El flujo de atención de solicitudes en tres niveles: autoservicio del usuario, Company Administrator (RLS) y Privacy Administrator (supervisión global sin acceso administrativo global, Sección 6.8).
- La ejecución técnica de eliminación y anonimización mediante **Crypto-Shredding**, la validación de retención legal y la resolución del problema de respaldos/PITR (Secciones 14, 16.2 y 25.5).
- El contrato público `IPrivacyApi`, los endpoints REST y la matriz completa de pruebas.

Este documento **no** define: el mecanismo criptográfico de identidad (Doc 04, Sección 2.2, Aprobado), la cadena de auditoría (Doc 11, Aprobado), las evidencias documentales (Doc 12, Aprobado) ni los plazos jurídicos definitivos por jurisdicción (Sección 25.5, especificación de Privacidad).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Programa integral de privacidad: minimización, finalidad definida, consentimiento, derechos ARCO/GDPR, anonimización, retención, trazabilidad | 16 |
| R2 | Autoservicio para usuarios; Company Administrator limitado a su empresa; CMP Admin supervisión y resolución global; estados, responsables, fechas e historial | 16.1 |
| R3 | Registro completo de consentimientos (usuario, finalidad, tipo, versión exacta del texto, fecha/hora, origen, estado, revocación, evidencia, historial) | 16.2 |
| R4 | La revocación no elimina la evidencia histórica | 16.2 |
| R5 | Eliminación/anonimización por Crypto-Shredding sin romper el encadenamiento de hashes de la auditoría | 14, 16.2 |
| R6 | Base jurídica registrada cuando el tratamiento no dependa del consentimiento | 16.2 |
| R7 | Rol Privacy Administrator: permisos específicos de privacidad, sin acceso administrativo global; operaciones auditadas | 6.8, 16.3 |
| R8 | Plazos por categoría documental, bases jurídicas por finalidad y jurisdicción, procedimientos de anonimización/eliminación y tratamiento de respaldos (definición final en especificación de Privacidad) | 25.5 |
| R9 | Sin PII directa en auditoría; personas referenciadas por UserId UUID v7 | 14 |
| R10 | UUID v7; UTC estricto; RLS por CompanyId | 24.1, 23.5, 4.2 |

---

## 2. Modelo de dominio de consentimientos y derechos ARCO/GDPR (`Cmp.Modules.Privacy.Domain`)

### 2.1. Agregado `ConsentRecord`

```csharp
// Cmp.Modules.Privacy.Domain/ConsentRecord.cs
namespace Cmp.Modules.Privacy.Domain;

public enum LegalBasis
{
    Consent,             // Consentimiento (art. 6.1.a GDPR / base ARCO)
    Contract,            // Ejecución de contrato
    LegalObligation,     // Obligación legal
    LegitimateInterest   // Interés legítimo (con evaluación registrada)
}

public enum ConsentStatus { Active, Revoked }

/// <summary>Registro completo de consentimiento (Sección 16.2). El registro de otorgamiento
/// es inmutable: la revocación crea una transición nueva, nunca sobrescribe el histórico.</summary>
public sealed class ConsentRecord
{
    public Guid ConsentId { get; }                // UUID v7 (Sección 24.1)
    public Guid UserId { get; }                   // UserId UUID v7 (sin PII, Sección 14)
    public Guid? CompanyId { get; }               // nullable: consentimientos de plataforma
    public string Purpose { get; }                // código de finalidad (p. ej. "terms.v1", "marketing.email")
    public LegalBasis LegalBasis { get; }         // base jurídica (Sección 16.2)
    public string TextVersion { get; }            // versión EXACTA del aviso/política aceptada
    public DateTimeOffset GrantedAt { get; }      // UTC timestamptz (Sección 23.5)
    public ConsentOrigin Origin { get; }          // IP / User-Agent (Sección 16.2)
    public ConsentStatus Status { get; }          // Active | Revoked (estado VIGENTE)
    public DateTimeOffset? RevokedAt { get; }     // fecha de revocación (Sección 16.2)
    public Guid? EvidenceDocumentId { get; }      // evidencia documental (Doc 12, ConsentEvidence)
    public IReadOnlyList<ConsentTransition> History => _history;   // historial append-only

    public static ConsentRecord Grant(/* ... */) { /* ... */ }

    /// <summary>Revocación (Sección 16.2): actualiza el estado vigente y agrega la transición
    /// al historial; NUNCA elimina ni sobrescribe el registro de otorgamiento ni su evidencia.</summary>
    public void Revoke(DateTimeOffset revokedAt, string reasonCode) { /* ... */ }
}

public sealed record ConsentOrigin(string? IpAddress, string? UserAgent);

/// <summary>Transición histórica inmutable del consentimiento (append-only, Sección 16.2).</summary>
public sealed record ConsentTransition(
    Guid TransitionId,          // UUID v7
    Guid ConsentId,
    string FromStatus,          // null en el otorgamiento
    string ToStatus,            // Granted | Revoked | Renewed
    DateTimeOffset OccurredAt,  // UTC
    string TextVersion,         // versión del texto vigente en la transición
    ConsentOrigin Origin,
    Guid? EvidenceDocumentId);
```

Reglas del agregado:

1. **`TextVersion` es la versión exacta del aviso/política aceptada** (Sección 16.2: "versión exacta del texto"): identificador inmutable del texto legal vigente al otorgar (p. ej. `terms-of-service@2026-01-15`); el texto completo se custodia versionado en Documents (`ConsentEvidence`) o en el repositorio de textos legales versionados.
2. **Inmutabilidad histórica (Sección 16.2: "la revocación no eliminará la evidencia histórica"):** `Grant` crea el registro y su primera transición (`Granted`); `Revoke` **no** modifica el otorgamiento: agrega una transición `Revoked` al historial append-only y actualiza el estado vigente (`Status`, `RevokedAt`) como proyección del historial. El registro de otorgamiento, su `TextVersion`, su evidencia y su `Origin` permanecen intactos para siempre.
3. **`EvidenceDocumentId`** referencia la evidencia documental en `cmp_documents` (Doc 12, `ConsentEvidence`): PDF firmado/aceptado, captura del flujo o registro del endpoint; la evidencia es inmutable y sobrevive a la revocación (Doc 12, Sección 4.3).
4. **`LegalBasis` registra la base jurídica** también cuando el tratamiento no depende del consentimiento (Sección 16.2: "también se registrará la base jurídica aplicable cuando el tratamiento no dependa del consentimiento").
5. **`Origin`** registra IP y User-Agent del otorgamiento/revocación (dato técnico de prueba, no PII de contacto; Sección 14).
6. **Re-otorgamiento:** un consentimiento revocado puede otorgarse de nuevo; genera un `ConsentRecord` nuevo (el histórico nunca se reutiliza) vinculado por `UserId` + `Purpose`.

### 2.2. Tablas físicas `cmp_privacy.consent_records` y `consent_transitions`

```text
cmp_privacy.consent_records
├── consent_id            uuid PRIMARY KEY          -- UUID v7
├── user_id               uuid NOT NULL             -- UserId UUID v7 (sin PII)
├── company_id            uuid NULL                 -- nullable (plataforma vs. empresa)
├── purpose               text NOT NULL             -- código de finalidad
├── legal_basis           text NOT NULL             -- Consent|Contract|LegalObligation|LegitimateInterest
├── text_version          text NOT NULL             -- versión exacta del texto aceptado
├── granted_at            timestamptz NOT NULL      -- UTC (Sección 23.5)
├── origin_ip             inet NULL
├── origin_user_agent     text NULL
├── status                text NOT NULL             -- Active|Revoked (estado vigente)
├── revoked_at            timestamptz NULL
├── evidence_document_id  uuid NULL                 -- FK lógica a cmp_documents (Doc 12)
└── ux_consent_user_purpose (UNIQUE: user_id, purpose) WHERE status = 'Active'  -- un consentimiento vigente por finalidad

cmp_privacy.consent_transitions
├── transition_id         uuid PRIMARY KEY          -- UUID v7
├── consent_id            uuid NOT NULL             -- FK a consent_records
├── from_status           text NULL
├── to_status             text NOT NULL             -- Granted|Revoked|Renewed
├── occurred_at           timestamptz NOT NULL      -- UTC
├── text_version          text NOT NULL
├── origin_ip             inet NULL
├── origin_user_agent     text NULL
└── evidence_document_id  uuid NULL
```

Reglas de persistencia:

1. **`consent_transitions` es append-only** (mismo patrón de defensa que Doc 11: `REVOKE UPDATE, DELETE` + trigger): el historial de consentimientos es la fuente de verdad; `consent_records.status` es una proyección del estado vigente.
2. **La revocación es una inserción, no una actualización de evidencia:** el registro de otorgamiento conserva su `GrantedAt`, `TextVersion`, `Origin` y evidencia; la revocación agrega la transición y actualiza solo el estado vigente (Sección 16.2).
3. **Política RLS dual (Doc 01, Sección 5.4):** las políticas RLS de `cmp_privacy` autorizan tres accesos diferenciados:
   - **(a) Titular autenticado sobre sus propios registros:** `user_id = app.current_user_id` — cubre tanto los registros vinculados a su empresa como los **globales de plataforma** (`company_id IS NULL`): el titular siempre ve sus propios consentimientos y solicitudes, pertenezcan a una empresa o a la plataforma.
   - **(b) Company Administrator únicamente sobre su empresa:** `company_id = app.current_company_id` — **excluye explícitamente los registros con `company_id IS NULL`** (consentimientos de plataforma): un administrador de empresa jamás ve registros globales ajenos a su empresa.
   - **(c) Privacy Administrator en supervisión global auditada:** acceso completo a `cmp_privacy` sin filtro de empresa, con auditoría de cada acceso (Sección 5, Doc 11).
4. **RLS:** `consent_records` y `consent_transitions` son tablas multi-tenant por `company_id` (Doc 01, Sección 5.4); los consentimientos de plataforma (`company_id` NULL) solo son visibles al propio usuario y a Privacy Administrator.

### 2.3. Agregado `DataSubjectRequest`

```csharp
// Cmp.Modules.Privacy.Domain/DataSubjectRequest.cs
namespace Cmp.Modules.Privacy.Domain;

public enum DataSubjectRequestType
{
    Access,              // Acceso: qué datos se tratan y con qué finalidad
    Rectification,       // Rectificación de datos inexactos
    Erasure,             // Eliminación (derecho al olvido → Crypto-Shredding)
    Anonymization,       // Anonimización por referencia (Sección 14)
    ConsentRevocation    // Revocación de consentimiento(s)
}

public enum DataSubjectRequestStatus
{
    Submitted,           // Presentada (autoservicio o administrador)
    InReview,            // En revisión (asignada a un responsable)
    PendingApproval,     // Pendiente de aprobación (bloqueos legales o doble control)
    Completed,           // Resuelta y ejecutada
    Rejected             // Rechazada (motivo registrado, sin PII)
}

/// <summary>Solicitud de ejercicio de derechos del titular (Sección 16.1): estados,
/// responsable, fechas e historial.</summary>
public sealed class DataSubjectRequest
{
    public Guid RequestId { get; }                // UUID v7 (Sección 24.1)
    public Guid UserId { get; }                   // titular (UUID v7, sin PII)
    public Guid? CompanyId { get; }               // nullable (solicitudes de plataforma)
    public DataSubjectRequestType RequestType { get; }
    public DataSubjectRequestStatus Status { get; }
    public Guid? AssignedToUserId { get; }        // responsable asignado (Privacy Admin / Company Admin)
    public DateTimeOffset SubmittedAt { get; }    // UTC
    public DateTimeOffset DueAt { get; }          // plazo legal configurable (Sección 25.5)
    public DateTimeOffset? ResolvedAt { get; }
    public string? ResolutionNotes { get; }       // SIN PII (Sección 14): motivo administrativo
    public IReadOnlyList<RequestTransition> History => _history;   // estados, responsables, fechas

    public static DataSubjectRequest Submit(
        Guid userId, Guid? companyId, DataSubjectRequestType requestType,
        DateTimeOffset dueAt, TimeProvider clock) { /* ... */ }

    public void AssignTo(Guid assignedToUserId) { /* ... */ }
    public void StartReview() { /* Submitted → InReview */ }
    public void MarkPendingApproval(string reason) { /* bloqueo legal o doble control */ }
    public void Complete(string resolutionNotes) { /* notes sin PII (sanitizadas, Doc 11, Sección 3.1) */ }
    public void Reject(string resolutionNotes) { /* motivo obligatorio */ }
}
```

Reglas del agregado:

1. **Estados y responsables** (Sección 16.1): `Submitted → InReview → (PendingApproval) → Completed | Rejected`, con `AssignedToUserId`, `SubmittedAt`, `DueAt`, `ResolvedAt` e `History` completo (cada transición es un registro con estado, responsable y timestamp).
2. **`DueAt` es el plazo legal configurable** (Sección 25.5): por defecto 30 días calendario (GDPR art. 12.3), configurable por jurisdicción; el job `PrivacySlaJob` del `CMP Worker` alerta las solicitudes próximas a vencer (75 % del plazo) y vencidas.
3. **`ResolutionNotes` sin PII** (Sección 14): texto administrativo sanitizado con el mismo criterio del `AuditPayloadSanitizer` (Doc 11, Sección 3.1); describe la resolución, nunca datos personales.
4. **`History` es append-only:** las transiciones de estado se agregan, nunca se reescriben; el historial completo es auditable (Sección 16.1: "estados, responsables, fechas e historial").
5. **`Erasure` y `Anonymization` comparten pipeline** (Sección 4): la eliminación destruye las claves de cifrado (irrecuperable); la anonimización destruye las claves y conserva los registros de negocio por referencia al UUID v7 (indistinguible de un usuario eliminado).

---

## 3. Flujo de atención de solicitudes de titulares y roles autorizados (Secciones 16.1 y 16.3)

### 3.1. Los tres niveles de operación

La Sección 16.1 define tres niveles de operación y la Sección 6.8 define el rol especializado. La matriz de autorización:

| Nivel | Actor | Alcance | Operaciones |
|---|---|---|---|
| 1. Autoservicio | Usuario titular (JWT contextual) | Sus propios datos | Consultar sus consentimientos activos, revocar consentimientos directamente, abrir solicitudes de acceso/rectificación/eliminación, consultar el estado de sus solicitudes |
| 2. Company Administrator | Admin de empresa | **Estrictamente limitado a los miembros de su `CompanyId`** (RLS, Doc 01, Sección 5.4): sin acceso a solicitudes de otras empresas ni de usuarios sin membresía en su empresa | Ver y gestionar solicitudes de usuarios de su empresa, asignar responsable interno, escalar a Privacy Administrator |
| 3. Privacy Administrator | Rol especializado (Doc 05, `Cmp.Modules.Authorization`) | **Supervisión y resolución global** de solicitudes y consentimientos | Resolver/aprobar/rechazar solicitudes, ejecutar Crypto-Shredding aprobado, gestionar políticas de retención de privacidad |

**Límites del Privacy Administrator (Sección 6.8):** tiene permisos específicos para gestionar privacidad, consentimientos y solicitudes de titulares, **sin acceso administrativo global**: no administra empresas, facturación, suscripciones, licencias, productos ni integraciones (sin bypass comercial); sus permisos son exclusivamente del dominio de privacidad (Doc 05, Sección 3.1). **Todas sus operaciones se registran en `Audit`** (categoría `Security` para accesos y resoluciones sensibles, `Identity` para operaciones de consentimiento), con el encadenamiento criptográfico del Doc 11.

### 3.2. Diagrama de secuencia del flujo de atención

```mermaid
sequenceDiagram
    autonumber
    participant U as Usuario titular (autoservicio)
    participant CA as Company Administrator
    participant PA as Privacy Administrator
    participant API as CMP API (Privacy)
    participant AUTH as Authorization (Doc 05)
    participant DB as PostgreSQL (RLS)
    participant AUD as Audit (Doc 11)

    rect rgb(235, 245, 255)
    Note over U: Nivel 1 — Autoservicio (Sección 16.1)
    U->>API: GET /api/v1/privacy/consents (propios)
    API-->>U: Consentimientos activos e históricos
    U->>API: POST /api/v1/privacy/consents/{id}/revoke
    API->>DB: Transición Revoked (append-only) + evidencia intacta
    U->>API: POST /api/v1/privacy/requests (Access | Rectification | Erasure)
    API-->>U: 201 RequestId + DueAt (plazo legal)
    end

    rect rgb(235, 255, 240)
    Note over CA: Nivel 2 — Company Administrator (limitado a su CompanyId)
    CA->>API: GET /api/v1/privacy/requests?companyId=propia
    API->>DB: RLS: app.current_company_id = su empresa (Doc 01, Sección 5.4)
    API-->>CA: Solo solicitudes de miembros de SU empresa
    CA->>API: POST /requests/{id}/assign (asignación interna)
    Note over API: Intento de acceso a otra empresa → 403/404 (RLS)<br/>y registro en Audit
    end

    rect rgb(255, 245, 235)
    Note over PA: Nivel 3 — Privacy Administrator (supervisión global)
    PA->>API: GET /api/v1/privacy/requests (global, cola de trabajo)
    PA->>API: POST /requests/{id}/approve-erasure (valida bloqueos legales, Sección 4)
    API->>API: Orquesta Crypto-Shredding con Identity (Doc 04, Sección 2.2)
    API-->>PA: Solicitud Completed + ResolutionNotes (sin PII)
    end

    Note over AUD: Cada operación de los 3 niveles queda auditada<br/>(Security/Identity) con actor, operación y resultado
```

Reglas del flujo:

1. **Autoservicio primero** (Sección 16.1): el usuario consulta sus consentimientos activos, revoca directamente (efecto inmediato sobre el estado vigente, sin borrar evidencia) y abre solicitudes sin intermediarios.
2. **Company Administrator con alcance estricto** (Sección 16.1: "solicitudes limitadas a su empresa"): el RLS filtra por su `CompanyId`; no ve solicitudes de otras empresas ni de usuarios sin membresía en la suya; no puede ejecutar Crypto-Shredding ni resolver solicitudes globales.
3. **Privacy Administrator con supervisión y resolución global** (Secciones 16.1 y 16.3): resuelve cualquier solicitud y supervisa el programa de privacidad, **sin acceso administrativo global** (no administra empresas, facturación, suscripciones ni licencias) y **sin bypass comercial**; sus operaciones se auditan en `Security`/`Identity` (Sección 16.3: "sus operaciones quedarán auditadas").
4. **Escalamiento:** una solicitud puede escalar de Company Administrator a Privacy Administrator (transición registrada en `History`); la resolución final de `Erasure`/`Anonymization` es siempre de Privacy Administrator (doble control).
5. **Plazos visibles:** `DueAt` y su semáforo (en plazo / próximo a vencer / vencido) son visibles en la cola de trabajo de ambos roles administrativos.

---

## 4. Ejecución técnica de eliminación y anonimización — Crypto-Shredding y respaldos (Secciones 14, 16.2 y 25.5)

### 4.1. Orquestación de borrado criptográfico (Crypto-Shredding)

Cuando una solicitud de `Erasure` o `Anonymization` es aprobada, el módulo Privacy **orquesta** la ejecución con Identity (Doc 04, Sección 2.2), sin tocar jamás `cmp_audit.audit_entries` (Doc 11, Sección 3.2):

```mermaid
sequenceDiagram
    autonumber
    participant PA as Privacy Administrator
    participant PRV as Privacy (Cmp.Modules.Privacy)
    participant IDE as Identity (Doc 04, Sección 2.2)
    participant SM as Secret Manager / KMS
    participant AUD as cmp_audit.audit_entries (Doc 11)

    PA->>PRV: Aprueba Erasure/Anonymization (validación de bloqueos legales previa)
    PRV->>PRV: 1. Verificar bloqueos legales (Sección 4.2)
    PRV->>IDE: 2. Solicitar Crypto-Shredding del UserId
    IDE->>IDE: 3. Destruir claves individuales de cifrado de PII en Secret Manager (irreversible)
    IDE->>IDE: 4. Purgar columnas cifradas de PII en cmp_identity.users (perfil → null/placeholder)
    IDE-->>PRV: 5. Confirmación de shredding (con evidencia técnica)
    PRV->>PRV: 6. Anonimizar evidencias de consentimiento por referencia (UserId UUID v7)
    PRV->>PRV: 7. Marcar solicitud Completed (notes sin PII)
    Note over AUD: cmp_audit.audit_entries NUNCA se modifica:<br/>la cadena de hashes queda 100 % intacta y en verde
    PRV->>AUD: 8. Registro de la ejecución (categoría Security, sin PII)
```

Reglas de la orquestación:

1. **Coordinación con Identity (Doc 04, Sección 2.2):** Privacy **no toca** las claves ni las tablas de identidad: emite el comando de Crypto-Shredding al módulo Identity (contrato `IIdentityPrivacyApi`), que ejecuta la destrucción irreversible de las claves individuales de cifrado de PII del `UserId` en Secret Manager y la purga de las columnas cifradas de `cmp_identity.users` (perfil → nulos/valores neutros).
2. **La cadena de auditoría queda 100 % intacta** (Doc 11, Sección 3.2): `cmp_audit.audit_entries` no se modifica; los registros conservan el `UserId` UUID v7 (ya no resoluble a datos personales) y su `EntryHash` sigue siendo válido; la verificación de cadena (Doc 11, Sección 4.3) permanece en verde tras el shredding.
3. **Irreversibilidad:** la destrucción de claves es permanente y no existe procedimiento de recuperación: la ejecución exige doble control (solicitud aprobada + ejecución por Privacy Administrator) y es **irreversible por diseño**.
4. **Anonimización por referencia:** tras el shredding, los registros de negocio (membresías históricas, auditoría, documentos) conservan el UUID v7 como referencia anónima; la Sección 14 lo define como "Anonimización por referencia".
5. **La ejecución es idempotente y verificable:** re-ejecutar el shredding de un usuario ya procesado es una no-operación verificable (claves ya inexistentes); la verificación posterior consulta a Identity por el estado de las claves.

### 4.2. Retención legal vs. eliminación: bloqueos legales previos

Antes de aprobar una solicitud de `Erasure`/`Anonymization`, Privacy valida **bloqueos legales** (Secciones 16.2 y 25.5):

| Bloqueo legal | Origen | Efecto |
|---|---|---|
| Usuario único representante de una empresa | Companies (Doc 03) | La solicitud queda `PendingApproval` hasta que la empresa designe otro representante o se disuelva |
| Evidencias de incidentes de seguridad en curso | SecurityIncidents (Sección 19.3) / Doc 12 (`IncidentEvidence`) | Retención mientras exista la obligación de conservación (Sección 13.6) |
| Obligaciones de facturación en curso | Billing (Docs 07 y 08): facturas emitidas con conservación legal | La PII se elimina al vencer el plazo legal de conservación fiscal; la solicitud queda `PendingApproval` con motivo |
| Litigio o requerimiento de autoridad | Registro de bloqueos legales | Suspensión de la ejecución hasta el vencimiento del bloqueo |

Reglas de retención legal vs. eliminación:

1. **Validación previa obligatoria:** antes de ejecutar el shredding, el pipeline consulta los bloqueos legales vigentes (representación legal, litigios, obligaciones fiscales, evidencias de incidentes); si existe bloqueo, la solicitud pasa a `PendingApproval` con el motivo registrado (sin PII) y se ejecuta al vencer la obligación.
2. **Eliminación parcial informada:** si solo parte de los datos está bloqueada, se ejecuta el shredding de lo no bloqueado y la solicitud queda `Completed` con `ResolutionNotes` que documentan la retención legal pendiente (sin PII).
3. **Evidencias de consentimiento anonimizadas por referencia** (Sección 16.2): tras el shredding, el registro de consentimiento y su evidencia documental **se conservan** referenciando al `UserId` UUID v7 (ya no resoluble a datos personales): la Sección 16.2 exige que la revocación/eliminación no elimine la evidencia histórica, y la Sección 14 exige que la auditoría jamás se toque.
4. **La revocación nunca elimina la evidencia histórica** (Sección 16.2): ni la revocación de un consentimiento ni la eliminación del titular borran el registro de otorgamiento ni su evidencia; solo se anonimizan por referencia al UUID v7.

### 4.3. Tratamiento de datos en respaldos (Sección 25.5)

La Sección 25.5 exige definir el tratamiento de datos incluidos en respaldos. La arquitectura de **Crypto-Shredding resuelve el problema de los backups/PITR inmutables sin reescribir cintas ni snapshots históricos**:

```mermaid
flowchart TD
    subgraph Backup["Respaldo / PITR histórico (inmutable)"]
        B1["cmp_identity.users<br/>columnas de PII CIFRADAS<br/>con clave individual del usuario"]
        B2["cmp_audit.audit_entries<br/>cadena de hashes intacta"]
        B3["cmp_privacy.consent_records<br/>referencias por UserId UUID v7"]
    end
    K["Secret Manager / KMS<br/>clave individual del usuario"] -->|"DESTRUIDA al ejecutar<br/>Erasure/Anonymization"| X["PII criptográficamente<br/>irrecuperable"]
    B1 -->|"aunque el backup se restaure<br/>en el futuro"| X
    B2 -->|"referencias por UUID v7<br/>(sin PII, Sección 14)"| Y["Anonimización por referencia<br/>conservada en el backup"]
```

Mecánica:

1. **La PII en respaldos está cifrada con claves individuales** (Doc 04, Sección 2.2): cada usuario tiene una clave individual o desacoplada en Secret Manager/KMS; los respaldos (backups completos y PITR/WAL) contienen las columnas de PII **ya cifradas**.
2. **Al ejecutar Erasure/Anonymization, la clave se destruye en Secret Manager** (Sección 4.1): la destrucción es inmediata y **no requiere tocar ningún respaldo histórico**.
3. **Restauración futura inofensiva:** si en el futuro se restaura un respaldo antiguo (PITR, snapshot, cinta), los registros de ese usuario reaparecen **cifrados con una clave que ya no existe**: la PII es **criptográficamente irrecuperable** (Sección 14: Crypto-Shredding). No hay que reescribir cintas ni snapshots históricos: el borrado viaja con la clave, no con los datos.
4. **Procedimiento post-restauración:** el runbook de restauración (Sección 20) incluye: restaurar → **no restaurar las claves destruidas** (el Secret Manager no las conserva) → ejecutar la verificación de cadena de auditoría (Doc 11, Sección 4.3) → re-verificar que los usuarios con shredding ejecutado siguen irrecuperables. La restauración nunca "revive" PII eliminada.
5. **Los metadatos no personales del respaldo** (UUIDs, estados, timestamps) se restauran normalmente: son la "anonimización por referencia" (Sección 14): el historial de negocio sobrevive sin PII.
6. **Definición final de plazos y bases jurídicas por jurisdicción** (Sección 25.5): se completa en la especificación de Privacidad operativa; este documento fija el mecanismo técnico (Crypto-Shredding) que hace la política ejecutable sobre respaldos inmutables.

---

## 5. Contrato público (`IPrivacyApi`), endpoints REST y matriz de pruebas

### 5.1. Contrato público `IPrivacyApi`

```csharp
// Cmp.Modules.Privacy.PublicApi/IPrivacyApi.cs
namespace Cmp.Modules.Privacy.PublicApi;

/// <summary>Contrato público en memoria del módulo Privacy (Doc 01, Sección 4.2).
/// Consultado por Identity al registrar/invitar usuarios (verificación de aceptación de
/// términos y consentimientos requeridos) y por Audit (verificación de evidencias).
/// Solo lectura; la operación viaja por los endpoints REST (Sección 5.2).</summary>
public interface IPrivacyApi
{
    /// <summary>Indica si el usuario tiene aceptados y vigentes los consentimientos
    /// requeridos para operar (consumido por Identity al registrar/invitar usuarios).</summary>
    Task<bool> HasRequiredConsentsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Consentimientos vigentes de un usuario por finalidad.</summary>
    Task<IReadOnlyList<ConsentSummaryDto>> GetActiveConsentsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Estado de un consentimiento específico (versión de texto, vigencia, revocación).</summary>
    Task<ConsentSummaryDto?> GetConsentAsync(Guid consentId, CancellationToken ct = default);

    /// <summary>Solicitudes de titulares abiertas de una empresa (para dashboard y SLA).</summary>
    Task<IReadOnlyList<DataSubjectRequestSummaryDto>> GetOpenRequestsAsync(
        Guid? companyId, CancellationToken ct = default);

    /// <summary>Indica si un UserId ya fue sometido a Crypto-Shredding (consumido por
    /// Identity en flujos de re-registro y por Audit para verificación de evidencias).</summary>
    Task<bool> IsShreddedAsync(Guid userId, CancellationToken ct = default);
}

public sealed record ConsentSummaryDto(
    Guid ConsentId, Guid UserId, string Purpose, string LegalBasis,
    string TextVersion, DateTimeOffset GrantedAt, string Status,
    DateTimeOffset? RevokedAt, Guid? EvidenceDocumentId);

public sealed record DataSubjectRequestSummaryDto(
    Guid RequestId, Guid UserId, string RequestType, string Status,
    DateTimeOffset SubmittedAt, DateTimeOffset DueAt, DateTimeOffset? ResolvedAt);
```

Consumidores:

| Consumidor | Uso |
|---|---|
| `Identity` (Doc 04) | Al registrar o invitar usuarios, verifica `HasRequiredConsentsAsync` (aceptación de términos y consentimientos requeridos) antes de activar la membresía |
| `Audit` (Doc 11) | Verifica evidencias de consentimiento referenciadas en registros de auditoría (por `EvidenceDocumentId` y `TextVersion`) |
| `Documents` (Doc 12) | Localiza evidencias de consentimiento (`ConsentEvidence`) para solicitudes de titulares |

Reglas del contrato:

1. **`HasRequiredConsentsAsync` es la puerta de entrada:** Identity no registra ni invita usuarios sin la aceptación vigente de los consentimientos requeridos (Sección 16.2); la verificación es por `purpose` + `TextVersion` vigente.
2. **Sin PII en el contrato:** todos los DTOs referencian personas por UUID v7 (Sección 14); los textos legales se resuelven por `TextVersion`, no se incrustan.
3. **Verificación de arquitectura:** ningún módulo distinto de Privacy referencia las tablas de `cmp_privacy` directamente (Doc 01, Sección 4.5).

### 5.2. Endpoints REST

Expuestos mediante `MapPrivacyEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.Privacy.Infrastructure` (Doc 01, Sección 4.1). La autorización combina rol (Doc 05) y RLS por `CompanyId` (Doc 01, Sección 5.4).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/privacy/consents` | Usuario (propios) / Privacy Admin (global) | `200` consentimientos con estado, versión de texto y evidencia | `403` |
| `POST` | `/api/v1/privacy/consents` | Usuario (otorgamiento, registro/invitación) | `201` + `ConsentId` | `400` (finalidad/texto inválido) |
| `POST` | `/api/v1/privacy/consents/{id}/revoke` | Usuario titular (propios) / Privacy Admin | `200` `Revoked` (evidencia histórica intacta) | `403`, `404`, `409` (ya revocado) |
| `GET` | `/api/v1/privacy/consents/{id}/history` | Usuario (propios) / Privacy Admin | `200` historial append-only de transiciones | `403`, `404` |
| `POST` | `/api/v1/privacy/requests` | Usuario (autoservicio) / Company Admin (miembros de su empresa) | `201` + `RequestId` + `DueAt` | `400`, `403` |
| `GET` | `/api/v1/privacy/requests` | Company Admin (su empresa, RLS) / Privacy Admin (global) | `200` cola de solicitudes con SLA | `403` |
| `GET` | `/api/v1/privacy/requests/{id}` | Titular (propia) / Company Admin (su empresa) / Privacy Admin | `200` solicitud con historial | `403`, `404` |
| `POST` | `/api/v1/privacy/requests/{id}/assign` | Company Admin (su empresa) / Privacy Admin | `200` asignación registrada | `403`, `409` |
| `POST` | `/api/v1/privacy/requests/{id}/start-review` | Company Admin / Privacy Admin | `200` `InReview` | `403`, `409` |
| `POST` | `/api/v1/privacy/requests/{id}/approve-erasure` | **Privacy Admin** (valida bloqueos legales) | `200` aprobada → ejecución de Crypto-Shredding | `403`, `409` (bloqueo legal) |
| `POST` | `/api/v1/privacy/requests/{id}/complete` | Privacy Admin | `200` `Completed` + notes sin PII | `403`, `409` |
| `POST` | `/api/v1/privacy/requests/{id}/reject` | Company Admin (su empresa) / Privacy Admin | `200` `Rejected` + motivo obligatorio | `400` (sin motivo), `403`, `409` |
| `POST` | `/api/v1/privacy/requests/{id}/export-data` | Privacy Admin | `200` paquete de acceso (portabilidad, JSON) | `403`, `409` |

Notas:

- **Toda operación queda auditada** (Sección 16.3): accesos, revocaciones, resoluciones y ejecuciones de Crypto-Shredding se registran en `Audit` (categoría `Security`/`Identity`) con el encadenamiento del Doc 11.
- **Política RLS dual en los endpoints (Sección 2.2, regla 3):** el autoservicio del titular se autoriza por `user_id = app.current_user_id` (incluye sus registros de plataforma con `company_id IS NULL`); el `Company Administrator` se autoriza por `company_id = app.current_company_id` (excluyendo los `company_id IS NULL`); el `Privacy Administrator` opera en supervisión global con auditoría de cada acceso. Un intento de acceso a otra empresa responde `403`/`404` y queda auditado.
- **La ejecución de Crypto-Shredding** (`approve-erasure`) exige rol Privacy Administrator, validación de bloqueos legales y doble control; es irreversible (Sección 4.1).
- **Ningún endpoint devuelve PII de terceros:** el autoservicio solo expone los datos del titular autenticado; las vistas administrativas exponen referencias por UUID v7.

### 5.3. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Otorgamiento de consentimiento | Registro completo: usuario, finalidad, base jurídica, versión exacta del texto, fecha/hora UTC, origen, estado `Active` |
| U2 | Revocación sin borrar evidencia | `Status = Revoked` + `RevokedAt`; el registro de otorgamiento, su `TextVersion`, origen y evidencia permanecen intactos (Sección 16.2) |
| U3 | Historial append-only de consentimiento | Cada transición (Granted/Revoked/Renewed) se agrega; ninguna se modifica ni elimina |
| U4 | Re-otorgamiento tras revocación | Nuevo `ConsentRecord` (nuevo `ConsentId`); el histórico conserva ambas transiciones |
| U5 | Ciclo de vida de solicitud | `Submitted → InReview → PendingApproval → Completed/Rejected` con `History` completo (estados, responsables, fechas) |
| U6 | `DueAt` configurable | Plazo legal configurable por jurisdicción; `PrivacySlaJob` alerta al 75 % y al vencimiento |
| U7 | `ResolutionNotes` sin PII | Notas con datos personales → rechazo (sanitizador, Doc 11, Sección 3.1) |
| U8 | Bloqueo legal detectado | `Erasure` con obligación fiscal vigente → `PendingApproval` con motivo (sin PII) |
| U9 | `ResolutionNotes` sanitizadas | Notas de resolución sin PII; texto administrativo permitido |
| U10 | Idempotencia de shredding | Re-ejecutar Crypto-Shredding de un usuario ya procesado → no-operación verificable |

**Pruebas de integración (Testcontainers: PostgreSQL real con RLS + Secret Manager de prueba):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Revocación sin borrar evidencia histórica | Revocación → transición `Revoked` agregada; registro de otorgamiento y evidencia documental intactos y consultables |
| I2 | Ejecución de Crypto-Shredding con cadena en verde | Claves destruidas en Secret Manager; columnas de PII purgadas; verificación de cadena del Doc 11 en verde (100 % intacta) |
| I3 | Irrecuperabilidad tras restauración de backup simulada | Backup restaurado → registros del usuario cifrados con clave destruida → PII irrecuperable; sin "resurrección" de PII |
| I4 | Aislamiento de Privacy Administrator frente a operaciones comerciales | Sin permisos sobre empresas, facturación, suscripciones, licencias ni productos (`403`); solo dominio de privacidad |
| I5 | Company Administrator limitado a su empresa | Ve solo solicitudes de miembros de su `CompanyId`; solicitud de otra empresa → `403`/`404` (RLS) y auditado |
| I6 | Autoservicio de revocación | El usuario revoca su consentimiento sin intermediarios; efecto inmediato; evidencia histórica conservada |
| I7 | Apertura de solicitud por autoservicio | `201` con `RequestId` y `DueAt`; estado `Submitted`; historial iniciado |
| I8 | Flujo completo de Erasure | Submitted → InReview → aprobación → Crypto-Shredding → `Completed`; auditoría en cada transición |
| I9 | Bloqueo legal: único representante | Solicitud `PendingApproval` hasta designar otro representante; ejecución al vencer la obligación |
| I10 | Bloqueo legal: facturación en curso | Shredding diferido al vencimiento fiscal; `ResolutionNotes` documentan la retención (sin PII) |
| I11 | Evidencia de consentimiento anonimizada por referencia | Tras shredding, el registro y la evidencia conservan el `UserId` UUID v7 (no resoluble); la evidencia documental sobrevive |
| I12 | Auditoría intacta tras shredding | `cmp_audit.audit_entries` sin modificaciones; verificación de cadena en verde (Doc 11, Sección 4.3) |
| I13 | `Identity` verifica consentimientos al invitar | Registro/invitación bloqueada sin aceptación vigente de términos requeridos |
| I14 | RLS en solicitudes | Usuario de empresa A no ve solicitudes de empresa B; Privacy Admin ve global (auditado) |
| I15 | Auditoría de operaciones de Privacy Admin | Cada acceso y resolución genera registro `Security`/`Identity` con actor y resultado |
| I16 | SLA de solicitudes | Alertas al 75 % del plazo y al vencimiento; vencidas visibles en la cola |
| I17 | Rechazo con motivo obligatorio | `Reject` sin motivo → `400`; con motivo → `Rejected` auditado |
| I18 | `ResolutionNotes` sin PII persistidas | Notas con email/teléfono rechazadas por el sanitizador; entrada no persistida |
| I19 | Irrecuperabilidad tras restauración (PITR simulada) | Restauración a punto previo → PII del usuario shredded irrecuperable (claves inexistentes); metadatos por referencia restaurados |
| I20 | Re-ejecución idempotente de shredding | Segunda ejecución → no-operación; estado verificado contra Identity |
| I21 | Revocación de consentimiento no borra evidencia documental | `EvidenceDocumentId` sigue existiendo en Documents (Doc 12) tras la revocación |
| I22 | Company Admin no ejecuta Crypto-Shredding | `403` (solo Privacy Admin); intento auditado |
| I23 | Plazo legal vencido | Alerta a Privacy Admin; solicitud marcada vencida en la cola |
| I24 | Sin PII en `ResolutionNotes` ni en auditoría | Barrido de solicitudes resueltas: ninguna nota contiene PII (Sección 14) |

**Criterios de aceptación generales:**

- Las pruebas de revocación sin borrado de evidencia (U2, I2), Crypto-Shredding con cadena en verde (I2), irrecuperabilidad tras restauración de backup (I3) y aislamiento del Privacy Administrator (I4) son **bloqueantes en CI/CD** (Sección 22.3).
- Ninguna operación de privacidad modifica `cmp_audit.audit_entries`; la cadena permanece 100 % verificable (Doc 11, Sección 3.2).
- La revocación de consentimientos y la eliminación de titulares jamás eliminan la evidencia histórica (Sección 16.2); solo se anonimizan por referencia al UUID v7 (Sección 14).
- Ningún endpoint ni DTO expone PII de terceros; el autoservicio solo expone los datos del titular autenticado.

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 6.8 Rol Privacy Administrator sin acceso administrativo global | Sección 3.1 |
| 13.6 Evidencias de consentimiento; conservación según obligaciones | Sección 4.2 |
| 14 Crypto-Shredding / Anonimización por referencia; cadena de auditoría intacta | Secciones 4.1, 4.3 |
| 14 Sin PII en auditoría; referencia por UserId UUID v7 | Secciones 2.1, 2.3, 4.2 |
| 16 Principios (minimización, finalidad, derechos, trazabilidad) | Secciones 1, 2 |
| 16.1 Autoservicio; Company Admin limitado a su empresa; CMP Admin supervisión global; estados, responsables, fechas e historial | Sección 3 |
| 16.2 Registro completo de consentimientos; revocación sin borrar evidencia; Crypto-Shredding sin romper la cadena; base jurídica | Secciones 2.1, 4.1, 4.2 |
| 16.3 Privacy Administrator especializado, sin acceso administrativo global, operaciones auditadas | Sección 3.1 |
| 13.6 Evidencias de consentimiento (ConsentEvidence, Doc 12) | Sección 4.2 |
| 19.3 Alertas y detección (SLA de solicitudes) | Sección 2.3 |
| 25.5 Plazos por categoría, bases jurídicas, procedimiento de anonimización, tratamiento de respaldos | Secciones 2.3, 4.2, 4.3 |
| 23.5 UTC estricto (`GrantedAt`, `SubmittedAt`) | Sección 2 |
| 24.1 UUID v7 no reutilizados | Sección 2 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 14 de la Sección 26 (Seguridad e incidentes), desarrollado en el Documento 14.

---

**Fin de la Especificación de Arquitectura N.º 13 — CMP v0.2.1**
