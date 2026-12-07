# CMP — Gestión Documental

**Especificación de Arquitectura N.º 12**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–11 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 12 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio y abstracción `IDocumentStorage` (`Cmp.Modules.Documents.Domain` & `Infrastructure`)
3. Pipeline de validación de seguridad y límites de ingesta (Sección 13.2)
4. Visualizador PDF integrado, búsqueda, cuotas y política de conservación (Secciones 13.3–13.6 y 19.5)
5. Contrato público (`IDocumentsApi`), endpoints REST y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **Documents** (`Cmp.Modules.Documents`), conforme a las Secciones 3.2, 13, 19.5 y 25.5 de la constitución v0.2.1 y a los Documentos 01–11 (Aprobados). Cubre:

- El agregado `DocumentMetadata` y la abstracción `IDocumentStorage` sobre Object Storage compatible con S3 (MinIO en desarrollo/staging; S3/R2/Blob en producción), con **prohibición absoluta de almacenamiento binario en PostgreSQL** (Sección 13.1).
- El pipeline obligatorio de validación de seguridad y límites de ingesta: límite estricto de 10 MB, validación multicapa del formato PDF exclusivo y cálculo de integridad SHA-256 en streaming (Sección 13.2).
- La visualización segura con visualizador PDF integrado, la búsqueda por metadatos, la política de conservación/inmutabilidad y las cuotas de almacenamiento (Secciones 13.3–13.6 y 19.5).
- El contrato público `IDocumentsApi`, los endpoints REST y la matriz completa de pruebas.

Este documento **no** define: el DDL físico canónico (Doc 02, Aprobado), la provisión de buckets (Doc 01, Sección 3.1, `deploy/`), ni la especificación de facturas externas (Doc 08, Aprobado).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Object Storage compatible con S3 desde el inicio, abstraído por `DocumentStorage` | 13.1 |
| R2 | En PostgreSQL solo metadatos (incluido SHA-256); el binario nunca en PostgreSQL (sin `BYTEA`) | 13.1 |
| R3 | Formato inicial PDF exclusivo; máximo 10 MB; validación de extensión, MIME y estructura real; controles de seguridad antes de permitir consulta | 13.2 |
| R4 | Visualizador PDF integrado: consultar, navegar páginas, zoom, descargar originales; consultas y descargas relevantes auditadas | 13.3 |
| R5 | Búsqueda por cliente, tipo, fecha y estado; sin búsqueda por contenido del PDF | 13.4 |
| R6 | Operaciones documentales sin notificaciones automáticas; registradas en auditoría | 13.5 |
| R7 | Facturas originales: conservación permanente, inmutabilidad, SHA-256 | 13.6 |
| R8 | Otros documentos: retención por categoría, archivo lógico permanente, eliminación física con autorización administrativa especial y auditoría | 13.6 |
| R9 | Cuotas configurables para documentos y otros datos operativos; alertas de capacidad | 19.5 |
| R10 | Plazos de conservación por categoría documental y bases jurídicas (definición final en especificación de Privacidad) | 25.5 |
| R11 | Metadatos en PostgreSQL con CompanyId y RLS (Doc 01, Sección 5); UUID v7; UTC estricto | 4.2, 24.1, 23.5 |

---

## 2. Modelo de dominio y abstracción `IDocumentStorage` (`Cmp.Modules.Documents.Domain` & `Infrastructure`)

### 2.1. Agregado `DocumentMetadata`

```csharp
// Cmp.Modules.Documents.Domain/DocumentMetadata.cs
namespace Cmp.Modules.Documents.Domain;

public enum DocumentType
{
    InvoiceOriginal,       // Factura original (comprobante PDF, Doc 08): inmutable, conservación permanente
    IncidentEvidence,      // Evidencia de incidente de seguridad (Sección 19.3)
    ConsentEvidence,       // Evidencia de consentimiento (Sección 16.2)
    GeneralCommercial      // Documento comercial general
}

public enum DocumentStatus { Active, LogicallyArchived, PhysicallyDeleted }

/// <summary>Metadatos del documento (Sección 13.1). El contenido binario NUNCA reside en
/// PostgreSQL: solo esta fila de metadatos, con el hash SHA-256 de integridad.</summary>
public sealed class DocumentMetadata
{
    public DocumentId Id { get; }                 // UUID v7 (Sección 24.1)
    public CompanyId CompanyId { get; }           // aislamiento multi-tenant (RLS, Doc 01, Sección 5)
    public string StorageKey { get; }             // clave determinista en Object Storage (Sección 2.3)
    public string FileName { get; }               // nombre original saneado (Sección 13.1)
    public string FileExtension { get; }          // siempre ".pdf" (Sección 13.2)
    public string MimeType { get; }               // siempre "application/pdf" (Sección 13.2)
    public long SizeBytes { get; }                // tamaño exacto en bytes (≤ 10 MB, Sección 13.2)
    public string Sha256Hash { get; }             // hash de integridad (hex, 64 chars, Sección 13.1)
    public DocumentType Type { get; }             // tipo documental (Sección 13.6)
    public DocumentStatus Status { get; }         // Active | LogicallyArchived | PhysicallyDeleted
    public Guid UploadedByUserId { get; }         // UserId UUID v7 (sin PII, Sección 14)
    public DateTimeOffset CreatedAt { get; }      // UTC timestamptz (Sección 23.5)

    /// <summary>Fábrica única: exige hash SHA-256 ya calculado por el pipeline de validación
    /// (Sección 3). No existe forma de crear metadatos sin hash ni StorageKey determinista.</summary>
    public static DocumentMetadata Create(
        CompanyId companyId, string fileName, long sizeBytes, string sha256Hash,
        DocumentType type, Guid uploadedByUserId, TimeProvider clock) { /* ... */ }

    public void Archive() { /* Active → LogicallyArchived (archivo lógico permanente, Sección 5.3) */ }
}

/// <summary>Value object de identificador (UUID v7, Sección 24.1).</summary>
public sealed record DocumentId(Guid Value);
```

Reglas del agregado:

1. **`Id` es UUID v7** generado por la aplicación (Sección 24.1); conocerlo no otorga autorización (el acceso se autoriza por rol + RLS, Sección 4.1).
2. **`FileName` se normaliza y sanitiza** al registrar: sin rutas, sin caracteres de control, longitud acotada; la extensión efectiva siempre es `.pdf` (Sección 13.2).
3. **`Sha256Hash` es obligatorio** (Sección 13.1): se calcula en streaming durante la ingesta (Sección 3.3) y se verifica en cada lectura (Sección 4.1).
4. **`Status` controla el ciclo de vida:** `Active` (disponible), `LogicallyArchived` (archivo lógico permanente, no visible en listados operativos pero conservado y consultable) y `PhysicallyDeleted` (metadatos retenidos como lápida; el objeto binario fue borrado del Object Storage, Sección 5.2).
5. **`PhysicallyDeleted` es terminal:** los metadatos nunca se eliminan (trazabilidad completa); el objeto binario sí puede borrarse con la autorización especial de la Sección 5.2.

### 2.2. Tabla `cmp_documents.document_metadata` — cero binario en PostgreSQL (Sección 13.1)

La Sección 13.1 es taxonómica: "El contenido binario nunca se almacenará en PostgreSQL (no se utilizará BYTEA)". El esquema `cmp_documents` lo garantiza por construcción:

```text
cmp_documents.document_metadata
├── id                  uuid PRIMARY KEY          -- DocumentId UUID v7
├── company_id          uuid NOT NULL             -- FK lógica a cmp_companies (RLS, Doc 01, Sección 5)
├── storage_key         text NOT NULL UNIQUE      -- clave determinista en Object Storage (Sección 2.3)
├── file_name           text NOT NULL             -- nombre normalizado (Sección 13.1)
├── file_extension      text NOT NULL             -- siempre ".pdf" (Sección 13.2)
├── mime_type           text NOT NULL             -- siempre "application/pdf" (Sección 13.2)
├── size_bytes          bigint NOT NULL CHECK (size_bytes > 0 AND size_bytes <= 10485760)
├── sha256_hash         char(64) NOT NULL         -- integridad (Sección 13.1)
├── document_type       text NOT NULL             -- InvoiceOriginal|IncidentEvidence|ConsentEvidence|GeneralCommercial
├── status              text NOT NULL             -- Active|LogicallyArchived|PhysicallyDeleted
├── uploaded_by_user_id uuid NOT NULL             -- UUID v7 (sin PII, Sección 14)
├── created_at          timestamptz NOT NULL      -- UTC (Sección 23.5)
└── CHECK (file_extension = '.pdf' AND mime_type = 'application/pdf')
```

**Prohibición absoluta de almacenamiento binario en PostgreSQL:** no existe ninguna columna `BYTEA` en `cmp_documents` ni en ningún otro esquema para contenido documental; el contenido binario reside **exclusivamente** en Object Storage compatible con S3. Esta regla es verificada por las pruebas de arquitectura (Doc 01, Sección 4.5) y por la matriz de pruebas (Sección 5.3, I2): cualquier columna `BYTEA` en el esquema `cmp_documents` es un defecto bloqueante. El contenido binario reside exclusivamente en Object Storage compatible con S3 — **MinIO** en desarrollo y staging, **S3 / R2 / Azure Blob** en producción — detrás de la interfaz `IDocumentStorage` (Sección 2.4).

Índices de búsqueda (Sección 5.2): `ix_documents_company_created (company_id, created_at DESC)`, `ix_documents_type_status (document_type, status)`, `ux_documents_storage_key (UNIQUE, storage_key)`.

### 2.3. Esquema determinista de `StorageKey` aislado por tenant

```text
tenants/{companyId}/{documentType}/{yyyy}/{MM}/{documentId}.pdf

Ejemplo:
tenants/0193b5a4-7c1d-7e2f-9a3b-4d5e6f708192/invoice-original/2026/12/0193b5a4-8e2f-7c4d-9b5a-1e2f3a4b5c6d.pdf
```

Reglas del `StorageKey`:

1. **Aislamiento por tenant en la propia clave:** el prefijo `tenants/{companyId}/` hace imposible una colisión entre empresas y permite políticas de ciclo de vida y cifrado por prefijo en el bucket; el `companyId` de la clave se valida siempre contra el `CompanyId` de los metadatos (defensa en profundidad contra RLS).
2. **Determinismo:** la clave es una función pura de `(companyId, documentType, createdAt, documentId)`: dos generaciones para el mismo documento producen la misma clave; el `documentId` (UUID v7) elimina colisiones dentro del mes.
3. **`documentType` en minúsculas-kebab** (`invoice-original`, `incident-evidence`, `consent-evidence`, `general-commercial`): facilita políticas de ciclo de vida por tipo (Sección 5.1).
4. **`documentId` como nombre de objeto:** el nombre de archivo en el bucket nunca es el nombre original del archivo (evita path traversal y colisiones); el nombre original vive solo en `file_name` de los metadatos.
5. **`ux_documents_storage_key` UNIQUE:** un objeto del bucket corresponde exactamente a un registro de metadatos; el huérfano (objeto sin metadatos o viceversa) se detecta con el job de conciliación (Sección 5.4).

### 2.4. Abstracción `IDocumentStorage` (Sección 13.1)

```csharp
// Cmp.BuildingBlocks.Storage/IDocumentStorage.cs
namespace Cmp.BuildingBlocks.Storage;

/// <summary>Abstracción de Object Storage compatible con S3 (Sección 13.1: "abstraído mediante
/// una interfaz DocumentStorage"). MinIO en desarrollo/staging; S3/R2/Blob en producción.
/// Ningún módulo conoce el proveedor concreto: solo esta interfaz.</summary>
public interface IDocumentStorage
{
    /// <summary>Sube el stream a la StorageKey determinista. El proveedor aplica cifrado
    /// en reposo (SSE-S3/SSE-KMS). Idempotente por clave: re-subir el mismo documentId
    /// con el mismo hash es una no-operación.</summary>
    Task UploadAsync(string storageKey, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Abre el stream de lectura del objeto (el proxy de visualización lo consume
    /// y lo verifica contra el SHA-256 de los metadatos, Sección 4.1).</summary>
    Task<Stream> OpenReadStreamAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Borra el objeto (solo eliminación física autorizada, Sección 5.2).</summary>
    Task DeleteObjectAsync(string storageKey, CancellationToken ct = default);

    /// <summary>Verifica la existencia del objeto (conciliación y health checks).</summary>
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);
}
```

Reglas de la abstracción:

1. **Un proveedor, una interfaz:** `MinIoDocumentStorage` (desarrollo/staging) y `S3DocumentStorage` (producción: AWS S3, Cloudflare R2 o Azure Blob con API S3) implementan la misma interfaz; los módulos consumidores no conocen el proveedor (Doc 01, Sección 4.4).
2. **Sin URLs públicas ni pre-firmadas de larga duración:** la lectura siempre pasa por el proxy backend autenticado (Sección 4.1); el bucket es privado y sin acceso anónimo.
3. **Cifrado en reposo obligatorio:** SSE-S3 (AES-256 gestionado por el proveedor) o SSE-KMS con clave gestionada en KMS (Sección 17.3); en MinIO se habilita cifrado SSE equivalente en desarrollo/staging. El cifrado en reposo es transparente para `IDocumentStorage` (lo aplica el proveedor al escribir).
4. **Credenciales del bucket** en Secret Manager (Sección 25.1), nunca en configuración de aplicación ni en la base de datos.

---

## 3. Pipeline de validación de seguridad y límites de ingesta (Sección 13.2)

### 3.1. Pipeline obligatorio en streaming

Todo documento pasa por el pipeline de validación **en streaming** (sin cargar el archivo completo en memoria) **antes de confirmar el alta**: el objeto solo se persiste en Object Storage y los metadatos en PostgreSQL si las tres etapas aprueban. El pipeline se ejecuta en el endpoint de subida (Sección 5.2) y es el único camino de entrada de binarios al sistema.

```mermaid
flowchart TD
    A["POST multipart (stream)"] --> B{"1. Límite de tamaño<br/>≤ 10.485.760 bytes"}
    B -->|"excede"| R1["413 Payload Too Large<br/>(rechazo inmediato, sin almacenar)"]
    B -->|"ok"| C{"2a. Extensión .pdf"}
    C -->|"no"| R2["400 invalid_document"]
    C -->|"ok"| D{"2b. Content-Type<br/>application/pdf"}
    D -->|"no"| R2
    D -->|"ok"| E{"2c. Firma mágica<br/>%PDF-1. / %PDF-2."}
    E -->|"no"| R2
    E -->|"ok"| F{"2d. Estructura real:<br/>trailer %%EOF, xref válido"}
    F -->|"corrupto / encriptado"| R2
    F -->|"ok"| G{"2e. Contenido activo peligroso<br/>/JS /JavaScript /OpenAction /Launch"}
    G -->|"presente"| R2
    G -->|"limpio"| H["3. SHA-256 en streaming<br/>(mientras se sube al bucket)"]
    H --> I["Persistir metadatos + hash<br/>(misma transacción, RLS)"]
    I --> J["201 Created + DocumentId"]
```

Reglas del pipeline:

1. **Streaming puro:** el archivo se procesa en un `Stream` de la request multipart; nunca se materializa completo en memoria ni en disco temporal; el hash y la subida al bucket ocurren sobre el mismo stream.
2. **Orden obligatorio:** tamaño → extensión → MIME → firma mágica → estructura → contenido activo → hash. Cualquier fallo aborta con `400`/`413` **sin** crear metadatos ni objeto en el bucket.
3. **El pipeline es la única puerta de entrada:** no existe ruta de alta que omita el pipeline (verificado por pruebas de arquitectura y por la matriz, Sección 5.3).

### 3.2. Límite estricto de tamaño: 10 MB

- **Máximo 10 MB = 10.485.760 bytes** (Sección 13.2), verificado **antes** de leer el cuerpo completo: el endpoint declara `MaxRequestBodySize = 10_485_760` y el pipeline corta la lectura al superar el umbral.
- El rechazo es **inmediato** con `413 Payload Too Large`, sin almacenar nada (ni parcialmente) en el bucket ni en la base de datos.
- El límite se valida también en `size_bytes` de los metadatos (`CHECK` en DDL, Sección 2.2) y se re-verifica contra el tamaño real del stream recibido: un `Content-Length` mentiroso no elude el corte por lectura.

### 3.3. Validación multicapa del formato PDF exclusivo (Sección 13.2)

La Sección 13.2 exige validar "extensión, MIME y estructura real del documento". La validación es **multicapa** (todas obligatorias, en orden):

| Capa | Verificación | Rechazo |
|---|---|---|
| 1. Extensión | `file_extension == ".pdf"` (case-insensitive) | `400` |
| 2. Content-Type | `application/pdf` en la cabecera de la parte multipart | `415 Unsupported Media Type` |
| 3. Firma mágica | Los primeros bytes son `%PDF-1.` o `%PDF-2.` (PDF 1.x/2.x) | `400` (archivo renombrado a `.pdf` que no es PDF real) |
| 4. Estructura real | Trailer `%%EOF` presente al final; tabla xref localizable; sin truncamiento | `400` (PDF corrupto o truncado) |
| 5. Sin cifrado con contraseña | El PDF no está encriptado de forma que impida la inspección estructural (`/Encrypt` con contraseña de apertura) | `400` (encrypted_pdf) |
| 6. Sin contenido activo peligroso | Ausencia de `/JS`, `/JavaScript`, `/OpenAction`, `/Launch`, `/AA` (acciones automáticas) y de archivos embebidos ejecutables | `400` (active_content_forbidden) |

```csharp
// Cmp.Modules.Documents.Infrastructure/PdfValidationPipeline.cs
public sealed class PdfValidationPipeline
{
    /// <summary>Validación multicapa del PDF (Sección 13.2) sobre el stream en curso.
    /// Devuelve el hash SHA-256 calculado en streaming o lanza DocumentValidationException
    /// con el motivo exacto. Se ejecuta ANTES de confirmar el alta (Sección 13.2:
    /// "controles de seguridad antes de permitir su consulta").</summary>
    public async Task<string> ValidateAndHashAsync(Stream pdfStream, string declaredContentType, CancellationToken ct)
    {
        // 1. Extensión y MIME ya validados por el binder del endpoint (capas 1-2).
        // 2. Firma mágica: leer los primeros 8 bytes; exigir "%PDF-1." o "%PDF-2.".
        //    Un .docx/.exe/.zip renombrado a .pdf se rechaza aquí (capa 3).
        // 3. Estructura: escanear el final del stream en busca de "%%EOF" y del trailer
        //    "startxref"; un stream truncado o sin xref se rechaza (capa 4).
        // 4. Escaneo de diccionarios peligrosos: rechazar presencia de "/JS", "/JavaScript",
        //    "/OpenAction", "/Launch", "/AA" en el cuerpo (capa 6): los PDFs con JavaScript
        //    embebido o acciones automáticas no se aceptan jamás.
        // 5. Cifrado: un PDF con /Encrypt que impida la inspección se rechaza (capa 5).
        // 6. Mientras se recorre el stream: SHA256.TransformBlock incremental (capa de integridad).
        // ...
    }
}
```

Reglas de la validación:

1. **PDF exclusivo** (Sección 13.2): cualquier otro formato se rechaza aunque el MIME lo declare; la firma mágica real (`%PDF-`) es la capa decisiva: un archivo renombrado a `.pdf` que no comienza con `%PDF-` se rechaza (prueba U6, Sección 5.3).
2. **Análisis estructural básico:** trailer `%%EOF` presente y localizable, `startxref`/xref coherente; un PDF truncado o corrupto se rechaza en la ingesta, no en la consulta.
3. **Contenido activo prohibido** (Sección 13.2: "controles de seguridad antes de permitir su consulta"): `/JS`, `/JavaScript`, `/OpenAction`, `/Launch`, `/AA` y archivos embebidos ejecutables implican rechazo; el visualizador integrado (Sección 4.1) renderiza en un contexto aislado, pero la defensa primaria es no aceptar el documento.
4. **PDFs encriptados:** se rechazan los que impidan la inspección estructural (contraseña de apertura); el cifrado de reposo lo aporta el proveedor (SSE), no el archivo.
5. **La validación ocurre antes de la consulta** (Sección 13.2): un documento solo existe en el sistema si pasó el pipeline completo; la consulta posterior confía en el hash y en el RLS.

### 3.4. Cálculo de integridad SHA-256 en streaming

1. **Cómputo en streaming:** el hash SHA-256 se calcula con `SHA256.HashData` incremental (`TransformBlock`/`TransformFinalBlock` o `IncrementalHash`) mientras el stream se consume para la validación y la subida: una sola pasada, sin buffers completos en memoria.
2. **Almacenamiento:** el hash (hex, 64 caracteres) se persiste en `document_metadata.sha256_hash` (Sección 13.1) en la misma transacción que el alta de los metadatos.
3. **Uso posterior:** el hash es la referencia de integridad para (a) la verificación en cada lectura (Sección 4.1), (b) la conciliación periódica contra el bucket (Sección 5.4), (c) la inmutabilidad de las facturas originales (Sección 5.1) y (d) la evidencia de integridad en auditoría e incidentes.
4. **Detección de duplicados:** el par `(companyId, sha256Hash)` puede indexarse para detectar re-subidas idénticas (deduplicación opcional por política); el `documentId` distinto genera `StorageKey` distinto, pero el hash idéntico permite detectar y rechazar o registrar duplicados según política.

---

## 4. Visualizador PDF integrado, búsqueda, cuotas y política de conservación (Secciones 13.3–13.6 y 19.5)

### 4.1. Visualización segura: proxy backend con verificación de integridad (Sección 13.3)

CMP tiene un **visualizador PDF integrado** (Sección 13.3) en el frontend React. El binario nunca se sirve desde el bucket: el backend actúa como **proxy de stream autenticado** que verifica integridad y autorización en cada entrega.

```mermaid
sequenceDiagram
    autonumber
    participant FE as Frontend React (visualizador PDF)
    participant API as CMP API (Documents)
    participant ST as IDocumentStorage (bucket privado)
    participant AUD as Audit (Doc 11)

    FE->>API: GET /api/v1/documents/{id}/content (JWT contextual, RLS por CompanyId)
    API->>API: Autorización (rol + RLS) + metadatos (status, tipo)
    API->>ST: OpenReadStreamAsync(storageKey)
    ST-->>API: Stream del objeto
    API->>API: Verificación SHA-256 en streaming contra sha256_hash
    alt Hash coincide
        API-->>FE: 200 stream (Content-Type: application/pdf, inline)
        FE->>FE: Render en visualizador: navegación por páginas y zoom
    else Hash NO coincide (corrupción/tampering)
        API-->>FE: 409 integrity_violation + SecurityIncident (Sección 19.3)
    end
    Note over AUD: Consulta y descarga auditadas (categoría Commercial/Security)<br/>sin notificaciones automáticas (Sección 13.5)
```

**Endpoints de entrega de contenido:**

| Endpoint | Comportamiento |
|---|---|
| `GET /api/v1/documents/{id}/content` | Stream inline (`Content-Type: application/pdf`, `Content-Disposition: inline`) para el visualizador: navegación por páginas y zoom en el cliente React |
| `GET /api/v1/documents/{id}/download` | Descarga del original (`Content-Disposition: attachment; filename="<file_name>"`) |

Reglas de visualización segura:

1. **Proxy backend autenticado:** el stream se entrega vía `/api/v1/documents/{id}/content` y `/download`, con JWT contextual (Doc 04, Sección 6) y **RLS por `CompanyId`** (Doc 01, Sección 5.4): un usuario solo accede a documentos de su empresa. **No se exponen URLs públicas pre-firmadas de larga duración**: el bucket es privado; cualquier URL pre-firmada, si algún día se justificara, sería de duración mínima (≤ 60 s) y excepcional, pero la arquitectura por defecto es el proxy.
2. **Verificación de integridad al servir:** el proxy calcula el SHA-256 del stream **al servirlo** y lo compara con `sha256_hash` de los metadatos; ante divergencia (corrupción en S3, manipulación), responde `409 integrity_violation`, registra el evento en `Audit` (categoría `Security`) y dispara `SecurityIncident` (Sección 19.3). El cliente nunca recibe un binario cuya integridad no pudo verificarse.
3. **Visualizador integrado (Sección 13.3):** el frontend React embebe un visor PDF (p. ej. pdf.js) que consume el endpoint de contenido: consultar, navegar páginas, aplicar zoom y descargar el original. El render ocurre en un contexto aislado (sandbox/iframe con `sandbox` restrictivo y CSP estricta); como los PDFs con contenido activo jamás ingresan (Sección 3.3), el riesgo residual es mínimo.
4. **Auditoría de consultas y descargas** (Sección 13.3): toda consulta de contenido y toda descarga generan registro en `Audit` (categoría `Commercial` para operaciones normales de negocio; `Security` para accesos administrativos o masivos), con actor, documento y origen (Doc 11, Sección 2.1).
5. **Sin notificaciones automáticas** (Sección 13.5): las operaciones documentales no disparan notificaciones; quedan registradas en auditoría.
6. **Cabeceras de seguridad en la entrega:** `Content-Disposition` explícita, `X-Content-Type-Options: nosniff`, `Cache-Control: private, no-store` (el contenido no se cachea en proxies compartidos).

### 4.2. Búsqueda por metadatos (Sección 13.4)

La búsqueda inicial (Sección 13.4) opera **exclusivamente sobre metadatos indexados**; **no se implementa búsqueda por contenido del PDF** (Sección 13.4: "No se implementará búsqueda por contenido del PDF"):

| Filtro | Columna indexada |
|---|---|
| Cliente/Empresa | `company_id` (implícito por RLS; filtro explícito para CMP Admin) |
| Tipo de documento | `document_type` (`ix_documents_type_status`) |
| Fecha | `created_at` (`ix_documents_company_created`) |
| Estado | `status` (`ix_documents_type_status`) |

Reglas de búsqueda:

1. **Sin indexación full-text del contenido binario** (Sección 13.4): no se extrae texto del PDF, no se crean índices de contenido, no se almacena texto extraído; la búsqueda por contenido queda explícitamente fuera de alcance.
2. **Búsqueda por cliente** (Sección 13.4) se resuelve por `CompanyId` (la "empresa cliente" del contexto CMP); la resolución de personas a empresas es responsabilidad de los módulos de negocio, no de Documents.
3. **RLS en toda búsqueda:** cualquier consulta filtra por `company_id` del contexto (Doc 01, Sección 5.4); CMP Admin consulta global con auditoría (Doc 11, Sección 5).

### 4.3. Conservación, inmutabilidad y eliminación (Sección 13.6)

| Tipo | Conservación | Inmutabilidad | Eliminación |
|---|---|---|---|
| `InvoiceOriginal` | **Permanente** | Inmutable (sin sobrescritura ni reemplazo; SHA-256 anclado) | **Nunca**: inmune a cuotas y a eliminación automática |
| `IncidentEvidence` | Según obligaciones aplicables (Sección 25.5) | Archivo lógico permanente | Solo eliminación física autorizada (Sección 5.2) |
| `ConsentEvidence` | Según obligaciones aplicables (Sección 25.5) | Inmutable mientras exista la obligación | Solo eliminación física autorizada |
| `GeneralCommercial` | Archivo lógico permanente por defecto | No inmutable (puede archivarse) | Solo eliminación física autorizada |

Reglas de conservación:

1. **Facturas originales (Sección 13.6):** conservación **permanente**, **inmutabilidad** (el objeto nunca se reemplaza ni se modifica; el SHA-256 ancla su integridad) e **inmunidad a cuotas y a eliminación automática**: ningún job de cuotas, retención o limpieza puede tocar un `InvoiceOriginal` (prueba I8, Sección 5.3). La inmutabilidad se refuerza con Object Lock/retención legal (WORM) en el prefijo `invoice-original/` cuando el proveedor lo soporta.
2. **Archivo lógico permanente (Sección 13.6: "se utilizará archivo lógico permanente"):** los documentos no facturas pasan a `LogicallyArchived` por defecto (nunca se borran por política de tiempo); permanecen conservados y consultables, fuera de los listados operativos.
3. **Eliminación física con autorización especial (Sección 13.6):** exige (a) rol **`CMP Admin Full`** con **step-up MFA** (re-autenticación reforzada, Doc 04, Sección 3.2), (b) **motivo obligatorio**, y (c) **auditoría reforzada** (categoría `Security`, con before/after del estado y del hash). El flujo: `LogicallyArchived` → autorización especial → borrado del objeto en Object Storage (`DeleteObjectAsync`) → `status = PhysicallyDeleted` (metadatos retenidos como lápida, jamás eliminados).
4. **Evidencias de incidentes y consentimientos** (Sección 13.6): su retención sigue las obligaciones aplicables (Sección 25.5; definición final en la especificación de Privacidad); mientras exista obligación, no son elegibles para eliminación.
5. **La eliminación física es excepcional y auditada:** motivo obligatorio, doble control (solicitud + aprobación por `CMP Admin Full` con step-up MFA), auditoría reforzada (Doc 11) y verificación posterior de que el objeto ya no existe en el bucket.

### 4.4. Cuotas de almacenamiento y alertas (Sección 19.5)

- **Cuotas configurables por empresa** (Sección 19.5) sobre el consumo agregado de `size_bytes` de documentos `Active` + `LogicallyArchived` (excluyendo `PhysicallyDeleted`).
- **Alertas de capacidad** (Sección 19.5): umbrales configurables (por defecto 80 % y 95 %) que generan alerta operativa a CMP Admin (Sección 19.3) y aviso al Company Administrator; las alertas **no borran nada**.
- **Las cuotas nunca borran facturas originales:** al alcanzar el límite, la ingesta de **nuevos** documentos se bloquea (`403 storage_quota_exceeded`) hasta liberar espacio o ampliar la cuota; los `InvoiceOriginal` existentes permanecen intactos y accesibles (Sección 13.6: conservación permanente e inmutabilidad).
- **Las cuotas nunca eliminan facturas originales** (Sección 13.6: conservación permanente): ningún proceso automático — cuotas, retención, ciclo de vida del proveedor — puede borrar un `InvoiceOriginal`; la regla se verifica en la matriz de pruebas (Sección 5.3, I8).
- **Job de cuotas:** el `CMP Worker` calcula el consumo por empresa (agregación de `size_bytes`) y emite las alertas de umbral; el consumo se expone en el dashboard (Sección 15.2).

### 4.5. Conciliación de integridad con el bucket

- El job `DocumentIntegrityReconciliationJob` del `CMP Worker` muestrea periódicamente documentos `Active`/`LogicallyArchived`, recalcula el SHA-256 del objeto en el bucket y lo compara con los metadatos; ante divergencia (corrupción en S3, borrado externo), genera evento en `Audit` (categoría `Security`) y `SecurityIncident` (Sección 19.3).
- Detecta además huérfanos en ambos sentidos (objeto sin metadatos, metadatos sin objeto) y los reporta para remediación manual auditada.

---

## 5. Contrato público (`IDocumentsApi`), endpoints REST y matriz de pruebas

### 5.1. Contrato público `IDocumentsApi`

```csharp
// Cmp.Modules.Documents.PublicApi/IDocumentsApi.cs
namespace Cmp.Modules.Documents.PublicApi;

/// <summary>Contrato público en memoria del módulo Documents (Doc 01, Sección 4.2).
/// Consumido por BillingDocuments (vinculación de comprobantes PDF a facturas externas,
/// Doc 08), Privacy (evidencias de consentimiento, Sección 16.2) y SecurityIncidents
/// (evidencias de incidentes, Sección 19.3). Solo lectura y verificación de integridad;
/// la ingesta y la operación viajan por los endpoints REST (Sección 5.2).</summary>
public interface IDocumentsApi
{
    /// <summary>Metadatos de un documento (sin contenido binario).</summary>
    Task<DocumentMetadataDto?> GetMetadataAsync(DocumentId id, CancellationToken ct = default);

    /// <summary>Verifica la integridad (SHA-256) del objeto en el bucket contra los metadatos.
    /// Consumida por SecurityIncidents para evidenciar integridad de comprobantes.</summary>
    Task<bool> VerifyIntegrityAsync(DocumentId id, CancellationToken ct = default);

    /// <summary>Documentos vinculados a una factura externa (por referencia lógica, Doc 02 R8).</summary>
    Task<IReadOnlyList<DocumentMetadataDto>> GetByExternalInvoiceAsync(
        string externalInvoiceNumber, Guid companyId, CancellationToken ct = default);

    /// <summary>Consumo de cuota de una empresa (bytes usados / cuota), para dashboard y alertas.</summary>
    Task<StorageQuotaUsageDto> GetQuotaUsageAsync(CompanyId companyId, CancellationToken ct = default);
}

public sealed record DocumentMetadataDto(
    Guid DocumentId, Guid CompanyId, string FileName, string FileExtension,
    string MimeType, long SizeBytes, string Sha256Hash, string DocumentType,
    string Status, Guid UploadedByUserId, DateTimeOffset CreatedAt);

public sealed record StorageQuotaUsageDto(long UsedBytes, long QuotaBytes, double UsageRatio);
```

Consumidores:

| Consumidor | Uso |
|---|---|
| `BillingDocuments` (Doc 08) | Vincula comprobantes PDF (`InvoiceOriginal`) a facturas externas por referencia lógica (`external_invoice_number`); consulta metadatos y verifica integridad |
| `Privacy` (Sección 16) | Localiza y gestiona evidencias de consentimiento (`ConsentEvidence`) para solicitudes de titulares |
| `SecurityIncidents` (Sección 19.3) | Adjunta y verifica evidencias de incidentes (`IncidentEvidence`); consume los eventos de integridad del job de conciliación |

Reglas del contrato:

1. **Solo lectura y verificación:** `IDocumentsApi` no expone mutación de binarios; la ingesta y la eliminación física viajan por los endpoints REST con su pipeline y autorizaciones (Secciones 3 y 4.3).
2. **Sin PII:** los metadatos expuestos son técnicos (Sección 14); el `FileName` es el nombre normalizado del archivo, no un dato de contacto.
3. **Verificación de arquitectura:** ningún módulo distinto de Documents referencia `IDocumentStorage` directamente; los consumidores pasan por `IDocumentsApi` (Doc 01, Sección 4.5).

### 5.2. Endpoints REST

Expuestos mediante `MapDocumentsEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.Documents.Infrastructure` (Doc 01, Sección 4.1). La autorización combina rol (Doc 05) y RLS por `CompanyId` (Doc 01, Sección 5.4).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `POST` | `/api/v1/documents` | Company Admin / Company User (según tipo); **`InvoiceOriginal`: exclusivo de CMP Admin** | `201` + `DocumentId` (pipeline completo, Sección 3) | `400` (formato/estructura), `413` (>10 MB), `415` (MIME), `403` (cuota/permiso) |
| `GET` | `/api/v1/documents` | Company Admin / CMP Admin | `200` búsqueda por metadatos (tipo, fecha, estado; RLS) | `403` |
| `GET` | `/api/v1/documents/{id}` | Usuario autorizado de la empresa | `200` metadatos | `403`, `404` |
| `GET` | `/api/v1/documents/{id}/content` | Usuario autorizado (RLS) | `200` stream inline (visualizador) | `403`, `404`, `409` (integridad) |
| `GET` | `/api/v1/documents/{id}/download` | Usuario autorizado (RLS) | `200` descarga del original | `403`, `404`, `409` (integridad) |
| `POST` | `/api/v1/documents/{id}/archive` | Company Admin | `200` `LogicallyArchived` | `403`, `404`, `409` (ya archivado) |
| `POST` | `/api/v1/documents/{id}/physical-delete` | **CMP Admin Full + step-up MFA** | `200` objeto borrado + `PhysicallyDeleted` | `403` (sin step-up o sin rol), `404`, `409` (tipo protegido) |
| `GET` | `/api/v1/documents/quota/{companyId}` | Company Admin (propia) / CMP Admin | `200` consumo y cuota | `403` |

Notas:

- **Ingesta de `InvoiceOriginal` exclusiva de `CMP Admin`:** la subida de documentos con `DocumentType.InvoiceOriginal` está restringida **exclusivamente a `CMP Admin`** (el comprobante PDF se registra desde la operación central de CMP, Doc 08). Los **`Company Administrator` tienen acceso de solo lectura** sobre las facturas de su empresa: visualización (`GET .../content`) y descarga (`GET .../download`) con RLS por `CompanyId`; **no** pueden subir, archivar ni eliminar facturas originales. Un intento de subida de `InvoiceOriginal` por un actor sin el rol `CMP Admin` responde `403 invoice_upload_forbidden` y queda auditado.
- Ningún endpoint expone URLs del bucket ni material de cifrado; el contenido solo fluye por el proxy autenticado (Sección 4.1).
- La eliminación física (`POST /api/v1/documents/{id}/physical-delete`) exige step-up MFA y motivo obligatorio; rechaza `InvoiceOriginal` con `409 protected_document_type` (Sección 4.3).
- Toda operación (alta, consulta de contenido, descarga, archivo, eliminación) queda auditada (Sección 4.1, regla 4) sin notificaciones automáticas (Sección 13.5).

### 5.3. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Límite de tamaño | Archivo de 10.485.761 bytes → `413 Payload Too Large`; nada persistido (ni bucket ni metadatos) |
| U2 | Límite exacto | Archivo de exactamente 10.485.760 bytes → aceptado |
| U3 | Extensión incorrecta | `.docx`/`.exe`/sin extensión → `400` |
| U4 | MIME incorrecto | `Content-Type` distinto de `application/pdf` → `415` |
| U5 | Firma mágica | Archivo que comienza con `%PDF-1.`/`%PDF-2.` pasa; cualquier otro encabezado → `400` |
| U6 | Archivo renombrado a `.pdf` que no es PDF real | `.zip`/`.exe`/`.docx` renombrado → rechazado por firma mágica (capa 3) |
| U7 | PDF corrupto/truncado | Sin `%%EOF` o sin xref → `400` |
| U8 | PDF encriptado con contraseña | Rechazo (`encrypted_pdf`) |
| U9 | Contenido activo | `/JS`, `/JavaScript`, `/OpenAction`, `/Launch`, `/AA` → `400` (`active_content_forbidden`) |
| U10 | SHA-256 en streaming | Hash incremental == hash de referencia del archivo completo; una sola pasada |
| U11 | StorageKey determinista | Misma `(companyId, type, createdAt, documentId)` → misma clave; prefijo `tenants/{companyId}/` correcto |
| U12 | Inmutabilidad de `InvoiceOriginal` | El agregado no expone operación de modificación ni de eliminación para el tipo |
| U13 | Transición de estado válida | `Active → LogicallyArchived` permitido; `PhysicallyDeleted` solo vía eliminación física autorizada |

**Pruebas de integración (Testcontainers: PostgreSQL real con RLS + MinIO real):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Ingesta válida end-to-end | PDF real ≤ 10 MB → `201`; objeto en bucket con SSE; metadatos con hash correcto |
| I2 | Cero binario en PostgreSQL | Barrido de esquema `cmp_documents`: ninguna columna `BYTEA`; el binario solo existe en el bucket |
| I3 | Rechazo de archivo > 10 MB | `413` inmediato; sin objeto en bucket ni metadatos |
| I4 | Rechazo de archivo renombrado a `.pdf` que no es PDF real | `400` por firma mágica (capa 3); sin persistencia |
| I5 | PDF con JavaScript embebido (`/JS`, `/OpenAction`) | Rechazo `400 active_content_forbidden` |
| I6 | PDF corrupto/truncado (sin `%%EOF`) | Rechazo en ingesta (`400`) |
| I7 | Verificación SHA-256 ante corrupción en S3 | Objeto alterado en el bucket → lectura responde `409 integrity_violation`; evento en `Audit` (Security) + `SecurityIncident` |
| I8 | Protección permanente de `InvoiceOriginal` | Intento de eliminación (cuota, job, endpoint) → `409 protected_document_type`; el objeto y sus metadatos permanecen intactos |
| I9 | Aislamiento RLS | Usuario de empresa A no accede (404/403) a documento de empresa B; consulta y descarga auditadas |
| I10 | Verificación SHA-256 al servir | Stream servido con hash verificado; corrupción simulada → `409` sin entregar el binario |
| I11 | Sin URLs pre-firmadas de larga duración | Ninguna respuesta contiene URL del bucket; el bucket es privado (acceso anónimo denegado) |
| I12 | Archivo renombrado (`.exe` → `.pdf`) con MIME falso | Rechazado por firma mágica aunque extensión y MIME digan PDF |
| I13 | Auditoría de consulta y descarga | Cada `content`/`download` genera registro en `Audit` (Commercial/Security) |
| I14 | Sin notificaciones automáticas | Operaciones documentales no disparan notificaciones (Sección 13.5) |
| I15 | Búsqueda por metadatos con RLS | Filtros tipo/fecha/estado funcionan; sin resultados fuera de la empresa del contexto |
| I16 | Cuota alcanzada | Ingesta bloqueada (`403 storage_quota_exceeded`); alerta emitida; `InvoiceOriginal` existente intacto y accesible |
| I17 | Eliminación física sin step-up MFA | `403`; sin borrado en bucket ni cambio de estado |
| I18 | Eliminación física autorizada (CMP Admin Full + MFA + motivo) | Objeto borrado del bucket; `status = PhysicallyDeleted`; auditoría reforzada; metadatos retenidos |
| I19 | Intento de eliminar `InvoiceOriginal` | `409 protected_document_type`; objeto y metadatos intactos |
| I20 | Conciliación detecta corrupción en bucket | Objeto modificado externamente → divergencia de hash → evento Security + incidente |
| I21 | Huérfanos | Objeto sin metadatos y metadatos sin objeto detectados y reportados |
| I22 | RLS en entrega de contenido | Documento de empresa B no servible con contexto de empresa A (404/403) |
| I23 | Cifrado en reposo | El objeto en MinIO/S3 está cifrado (SSE); verificación de configuración del bucket |
| I24 | Idempotencia de subida | Re-subida del mismo documentId con mismo hash → no duplica objeto ni metadatos |
| I25 | Ingesta de `InvoiceOriginal` por Company Administrator | `403 invoice_upload_forbidden`; auditado; sin objeto ni metadatos |
| I26 | Company Administrator visualiza/descarga facturas de su empresa | `content`/`download` con RLS funcionan; subida/archivo/eliminación denegados (`403`) |

**Criterios de aceptación generales:**

- Las pruebas de límite de tamaño (U1–U2, I3), validación multicapa (U5–U9, I4–I5), integridad SHA-256 (U10, I7, I20), protección de `InvoiceOriginal` (I19) y aislamiento RLS (I9, I17) son **bloqueantes en CI/CD** (Sección 22.3).
- Ninguna columna `BYTEA` existe en `cmp_documents` (verificación de arquitectura bloqueante, I2).
- Ninguna consulta ni descarga evade el proxy autenticado con verificación SHA-256 y RLS; toda consulta y descarga queda auditada (Sección 13.3) sin notificaciones automáticas (Sección 13.5).
- Ningún proceso automático puede borrar un `InvoiceOriginal`; la eliminación física de otros tipos exige `CMP Admin Full` + step-up MFA + motivo + auditoría reforzada (Sección 13.6).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 3.2 Object Storage S3/MinIO en el stack tecnológico | Secciones 2.2, 2.4 |
| 13.1 Object Storage abstraído; solo metadatos + SHA-256 en PostgreSQL; sin BYTEA | Secciones 2.1, 2.2, 2.4 |
| 13.2 PDF exclusivo; 10 MB; validación de extensión, MIME y estructura real; controles antes de consulta | Sección 3 |
| 13.3 Visualizador integrado; consultar, navegar, zoom, descargar; auditoría | Sección 4.1 |
| 13.4 Búsqueda por cliente, tipo, fecha, estado; sin búsqueda por contenido | Sección 4.2 |
| 13.5 Sin notificaciones automáticas; registro en auditoría | Sección 4.1 |
| 13.6 Facturas originales permanentes e inmutables; archivo lógico; eliminación con autorización especial | Sección 4.3 |
| 14 Auditoría de operaciones documentales | Secciones 4.1, 4.3 |
| 19.5 Cuotas configurables y alertas de capacidad | Sección 4.4 |
| 19.3 Detección de amenazas (integridad, conciliación) | Secciones 4.1, 4.5 |
| 25.5 Plazos por categoría documental y bases jurídicas | Sección 4.3 |
| 4.2 RLS por CompanyId en metadatos | Secciones 2.2, 4.1, 4.2 |
| 23.5 UTC estricto (`created_at`) | Sección 2.1 |
| 24.1 UUID v7 no reutilizados | Sección 2.1 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 13 de la Sección 26 (Privacidad), desarrollado en el Documento 13.

---

**Fin de la Especificación de Arquitectura N.º 12 — CMP v0.2.1**
