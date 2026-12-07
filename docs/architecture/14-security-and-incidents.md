# CMP — Seguridad e Incidentes

**Especificación de Arquitectura N.º 14**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–13 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 14 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Clasificación de la información, gestión de secretos y cifrado (Secciones 17.1, 17.2 y 17.3)
3. Protección perimetral de API, rate limiting y respuesta automatizada ante amenazas (Sección 17.4)
4. Modelo de dominio y gestión integral de incidentes de seguridad (Sección 18)
5. Contrato público (`ISecurityIncidentsApi`), endpoints REST y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del módulo **SecurityIncidents** (`Cmp.Modules.SecurityIncidents`) y la arquitectura transversal de seguridad de CMP, conforme a las Secciones 17, 18 y 25.6 de la constitución v0.2.1 y a los Documentos 01–13 (Aprobados). Cubre:

- La matriz de clasificación de la información en 4 niveles con la ubicación explícita de cada activo de CMP y sus controles (Sección 17.1).
- La arquitectura de gestión de secretos por entorno y componente, y el calendario de rotación sin downtime de todas las claves del sistema (Sección 17.2).
- La protección perimetral de la API, el rate limiting multinivel y la detección de anomalías con respuesta automatizada acotada (Sección 17.4).
- El agregado `SecurityIncident`, su ciclo de vida, la distinción formal frente a errores operativos de integración y la política de retención inmutable (Sección 18).
- El contrato público `ISecurityIncidentsApi`, los endpoints REST y la matriz completa de pruebas.

Este documento **no** define: la infraestructura de despliegue (Doc 01, Sección 3.1, `deploy/`), el mecanismo criptográfico de identidad (Doc 04, Aprobado), la cadena de auditoría (Doc 11, Aprobado) ni la operación de respaldos (Sección 19.2, especificación de Operación).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | 4 niveles de clasificación (Pública, Interna, Confidencial, Restringida); credenciales y secretos = Restringida; datos restringidos nunca en logs | 17.1 |
| R2 | Desarrollo: variables de entorno, archivos secretos protegidos, credenciales independientes; Producción: gestor centralizado, control por componente, rotación, revocación, auditoría | 17.2 |
| R3 | TLS en tránsito, cifrado de discos y respaldos, cifrado adicional de campos sensibles, claves independientes, gestión centralizada, rotación y revocación; contraseñas con hashing seguro (no reversible) | 17.3 |
| R4 | Protección de API: authn/authz, rate limiting, WAF, OWASP Top 10, DDoS, detección de anomalías, alertas, respuesta automatizada | 17.4 |
| R5 | Las respuestas automáticas limitan el impacto y evitan suspensiones indiscriminadas de clientes | 17.4 |
| R6 | Sistema integral de incidentes: estados Detectado/EnInvestigacion/EnMitigacion/Resuelto/Cerrado; severidad, responsable, cronología, acciones, evidencias, seguimiento, historial | 18 |
| R7 | Los incidentes se diferencian de los errores operativos de integración | 18 |
| R8 | Retención: logs de seguridad 90 días; incidentes permanentes; evidencias según su naturaleza; auditoría con configuración independiente | 18.1 |
| R9 | Umbrales de rate limiting y política de respuesta automática definidos (valores iniciales aquí, ajuste final en Operación) | 25.6 |
| R10 | UUID v7; UTC estricto; sin PII en logs; auditoría de todo | 24.1, 23.5, 14 |

---

## 2. Clasificación de la información, gestión de secretos y cifrado (Secciones 17.1, 17.2 y 17.3)

### 2.1. Matriz de clasificación de la información (Sección 17.1)

Los cuatro niveles de la Sección 17.1 se materializan en la siguiente matriz de activos de CMP. **Regla transversal absoluta: los datos `Restringidos` jamás aparecen en logs, trazas OTel, mensajes de error, eventos ni auditoría** (Sección 17.1: "los datos restringidos nunca aparecerán en logs"); su presencia es un defecto bloqueante detectado en CI (Doc 11, Sección 3.1) y en runtime por el sanitizador de telemetría (Sección 2.4).

| Nivel | Definición | Activos de CMP | Controles obligatorios |
|---|---|---|---|
| **1. Pública** | Información publicable sin restricción | Catálogo de productos y módulos (Doc 06), textos legales versionados, documentación de API pública, estado de servicio | Integridad (firma/HTTPS); sin control de confidencialidad |
| **2. Interna** | Datos operativos no sensibles de negocio | Metadatos de documentos (Doc 12), métricas del dashboard (Sección 15.2), configuración no secreta, `state_digest` del Sync Digest (Doc 09) | Acceso autenticado; RLS por empresa; no publicables |
| **3. Confidencial** | Datos de negocio y personales bajo control | PII cifrada en `cmp_identity` (Doc 04, Sección 2.2), facturas y datos comerciales (Docs 07/08), metadatos de documentos (Doc 12), registros de auditoría (Doc 11), consentimientos (Doc 13) | Cifrado en reposo, RLS, autorización por rol, auditoría de acceso, minimización |
| **4. Restringida** | Credenciales, secretos y material criptográfico | Tokens JWT y Refresh Tokens (Doc 04), claves privadas ES256 de JWT/Leases, `ClientSecret` M2M y sus peppers (Doc 09), secretos HMAC de webhooks (Doc 10), claves individuales de Crypto-Shredding (Doc 13), pepper de identidad, claves SSE/KMS del bucket, cadenas de conexión | **Prohibición absoluta en logs/trazas OTel** (Sección 17.1); solo en Secret Manager; acceso auditado; rotación obligatoria; nunca en BD en claro (solo hash con pepper o referencia `key_id`) |

Reglas de clasificación:

1. **Credenciales y secretos = Restringida** (Sección 17.1): todo secreto vive en Secret Manager; en base de datos solo existen hashes con pepper o referencias `key_id`; en logs jamás.
2. **Prohibición absoluta en logs/trazas OTel** (Sección 17.1): ningún dato Restringido (tokens, secretos, claves, hashes de sesión) puede aparecer en logs de aplicación, spans de OpenTelemetry ni mensajes de excepción; el `AuditPayloadSanitizer` (Doc 11, Sección 3.1) y el redactor de telemetría (Sección 2.4) lo fuerzan; su presencia es defecto bloqueante en CI (Sección 22.3).
3. **La clasificación se declara en el código:** los tipos que portan datos sensibles se anotan (`[RestrictedData]`); las pruebas de arquitectura impiden serializarlos a logs (Sección 6.4, U7).
4. **La política de auditoría mantiene su configuración independiente** (Sección 18.1): la retención de logs de seguridad no altera las políticas de retención de `cmp_audit` (Doc 11, Sección 6.2).

### 2.2. Arquitectura de gestión de secretos y rotación (Sección 17.2)

**Separación estricta por entorno (Sección 17.2):**

| Entorno | Mecanismo | Reglas |
|---|---|---|
| `Development` | Variables de entorno / secret files protegidos y aislados por desarrollador; credenciales independientes (nunca las de staging/producción) | Valores de prueba; sin secretos reales; `.env` fuera del repositorio (`.gitignore`); rotación no aplicable |
| `Staging` / `Production` | **Secret Manager centralizado** (AWS Secrets Manager / Azure Key Vault / HashiCorp Vault) | Identidad de carga por componente, mínimo privilegio, rotación, revocación y auditoría de acceso (Sección 17.2) |

**Identidad de carga por componente (Sección 17.2: "control de acceso por componente"):** cada componente accede únicamente a los secretos que necesita, mediante identidad de carga propia (managed identity / IAM role / workload identity):

| Componente | Secretos que puede leer | Secretos que NO puede leer |
|---|---|---|
| `Cmp.Api` | Claves de firma JWT (pública+privada ES256), pepper de identidad, claves SSE del bucket, credenciales de BD (rol `cmp_app`), claves HMAC de webhooks | Claves de Crypto-Shredding (solo Identity), credenciales del rol Worker |
| `Cmp.Worker` | Credenciales de BD (rol `cmp_worker`), claves HMAC de webhooks (para firmar entregas), credenciales del bucket | Clave privada de firma de tokens de usuario (solo API), peppers de verificación M2M si se aíslan |
| `Cmp.Modules.Identity` (vía API) | Pepper de identidad, claves de cifrado de PII (vía servicio de claves) | Secretos HMAC de webhooks (solo Events/Worker) |
| Productos satélite | Sus propios secretos (M2M, HMAC de webhooks) en su Secret Manager | — |

Reglas de la gestión de secretos:

1. **Mínimo privilegio por componente** (Sección 17.2): la identidad de `Cmp.Api` no puede leer los secretos exclusivos del Worker y viceversa; las políticas del Secret Manager se declaran por componente y se auditan (accesos registrados por el propio gestor).
2. **Ningún secreto en el repositorio ni en imágenes:** el escaneo de secretos es bloqueante en CI (Sección 22.3); los valores de desarrollo son credenciales independientes e inútiles fuera del entorno local.
3. **Revocación inmediata:** cualquier secreto puede revocarse sin despliegue (Sección 17.2); la revocación de emergencia es parte del runbook de incidentes (Sección 4.4).
4. **Auditoría de acceso a secretos:** el Secret Manager registra cada lectura (identidad, secreto, timestamp); las lecturas anómalas (componente equivocado, volumen inusual) son señal de detección (Sección 3.4).

### 2.3. Calendario y protocolo de rotación sin downtime

| Clave / secreto | Rotación programada | Rotación por evento | Mecanismo sin downtime |
|---|---|---|---|
| Claves asimétricas ES256 (firma JWT) | Anual | Compromiso sospechado | Kid múltiple: se publica la clave pública nueva, se firma con la nueva (`kid` en header) y la antigua queda solo para verificación durante la ventana (Doc 04, Sección 6.2) |
| Claves de firma de `SignedLicenseLease` (ES256) | Anual | Compromiso | Mismo patrón `kid` dual; los leases antiguos siguen verificándose hasta su expiración natural (Doc 07, Sección 5) |
| Pepper HMAC de identidad | Anual | Compromiso | Doble verificación durante la ventana: hash nuevo + hash anterior (patrón Doc 09, Sección 3.3) |
| Peppers HMAC de secretos M2M | Anual | Compromiso | Rotación con ventana de gracia: hasta dos secretos activos por `ClientId` (Doc 09, Sección 3.3) |
| Secretos HMAC de webhooks | Semestral | Compromiso | Rotación por endpoint con `X-CMP-Key-Id` y ventana de doble verificación (Doc 10, Sección 5.1) |
| Claves individuales de Crypto-Shredding | No se rotan (se destruyen) | N/A | Su ciclo de vida es otorgamiento → destrucción (Doc 13, Sección 4.1); rotarlas invalidaría el shredding |
| Claves SSE/KMS del bucket | Anual | Compromiso | Re-cifrado asíncrono de objetos o claves de datos envueltas (según proveedor) |
| Credenciales de BD y del bucket | Semestral | Compromiso | Doble credencial con ventana de gracia (mismo patrón M2M) |

Protocolo de rotación sin downtime (común a todas las claves):

1. **Doble clave con ventana de gracia:** la clave nueva se publica y se usa para firmar de inmediato; la anterior queda **solo para verificación** hasta el vencimiento de la ventana (por defecto 72 h, configurable); el consumidor resuelve por identificador de clave (`kid` / `X-CMP-Key-Id`).
2. **Revocación al vencer la ventana:** el `CMP Worker` purga la clave anterior al vencer la ventana (mismo patrón que `CredentialRotationSweeper`, Doc 09, Sección 3.3).
3. **Revocación inmediata ante compromiso:** la rotación de emergencia invalida ambas claves de inmediato (sin ventana) y genera incidente (Sección 4).
4. **La rotación se audita** (categoría `Security`) y se ensaya en staging antes de cada rotación programada de producción.

### 2.4. Cifrado (Sección 17.3)

| Aspecto | Regla |
|---|---|
| En tránsito | HTTPS/TLS 1.2+ (1.3 preferente) en toda comunicación externa e interna (Sección 17.3) |
| En reposo (BD) | Cifrado de discos del proveedor + cifrado adicional de campos sensibles (PII en `cmp_identity`, Doc 04, Sección 2.2) |
| En reposo (objetos) | SSE-S3/SSE-KMS en el bucket (Doc 12, Sección 2.4) |
| Respaldos | Cifrados (Sección 17.3); la PII además cifrada por campo con claves individuales (Crypto-Shredding, Doc 13, Sección 4.3) |
| Contraseñas | Hashing seguro con **Argon2id** (parámetros OWASP definidos en el Documento 04, Sección 2.3), jamás cifrado reversible (Sección 17.3) |
| Claves | Independientes por propósito y por usuario (Crypto-Shredding), gestión centralizada, rotación y revocación (Sección 17.3) |

---

## 3. Protección perimetral de API, rate limiting y respuesta automatizada ante amenazas (Sección 17.4)

### 3.1. Capas de defensa perimetral

| Capa | Implementación |
|---|---|
| **TLS 1.2/1.3 obligatorio** | Terminación TLS en el balanceador/CDN; TLS 1.0/1.1 rechazados; HSTS con `max-age` largo y `includeSubDomains` (Sección 17.3) |
| **WAF (reglas OWASP Top 10)** | Managed rules + reglas propias: inyección SQL/NoSQL, XSS, path traversal, SSRF, deserialización insegura; modo bloqueo en producción, monitorización en staging (Sección 17.4) |
| **Protección DDoS** | Absorción en el edge (CDN/proveedor), rate limiting en origen como segunda línea (Sección 17.4) |
| **Cabeceras de seguridad estrictas** | `Strict-Transport-Security: max-age=31536000; includeSubDomains`, `Content-Security-Policy` restrictiva (default-src 'self'; sin inline scripts), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY` (o CSP `frame-ancestors 'none'`), `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy` mínima |
| **Autenticación y autorización** | JWT cortos + Refresh Token rotado (Doc 04), M2M con capacidades (Doc 09), RLS por empresa (Doc 01, Sección 5.4) |
| **Validación de entrada** | Validación estricta de contratos (OpenAPI), límites de tamaño (Doc 12, Sección 3.2), sanitización de payloads (Doc 11, Sección 3.1) |

Reglas perimetrales:

1. **WAF delante de la API** (Sección 17.4): reglas OWASP Top 10 en modo bloqueo; las reglas se versionan y se prueban en staging antes de activarse en producción.
2. **Cabeceras estrictas en todas las respuestas:** `HSTS`, `CSP` restrictiva (el visualizador PDF de Doc 12 corre en sandbox con CSP propia), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Cache-Control: private, no-store` en contenido sensible.
3. **Defensa en profundidad:** el WAF es la primera capa; la autenticación, autorización, RLS y validación de contratos son las capas internas; ninguna capa confía en la anterior.

### 3.2. Rate limiting multinivel (Secciones 17.4 y 25.6)

Umbrales diferenciados por vector (valores iniciales; ajuste final en la especificación de Operación, Sección 25.6):

| Vector | Clave de limitación | Umbral inicial | Respuesta |
|---|---|---|---|
| Login / MFA / password-recovery (públicos) | Por IP **+** `email_hash` (hash del identificador declarado, sin PII en logs) | 5 intentos/min por IP; 3 por cuenta en 15 min | `429 Too Many Requests` + `Retry-After` |
| Endpoints M2M | Por `ClientId` | 600 req/min por credencial (configurable por producto) | `429` + `Retry-After`; abuso sostenido → señal de anomalía |
| Endpoints autenticados (usuarios) | Por `UserId` y por `CompanyId` | 300 req/min por usuario; 20.000 req/min por empresa | `429` + `Retry-After` |
| Webhooks entrantes (si los hubiera) | Por endpoint registrado | — | `429` + `Retry-After` |

Reglas del rate limiting:

1. **Multinivel por vector** (Sección 25.6): los endpoints públicos se limitan por IP + `email_hash` (mitiga fuerza bruta distribuida y dirigida); los M2M por `ClientId`; los autenticados por `CompanyId` y `UserId`.
2. **Respuesta estándar `429 Too Many Requests` con `Retry-After`** (segundos) en todas las capas; el exceso se registra como señal (Sección 3.4) sin incluir el cuerpo de la request en logs.
3. **Los umbrales son configurables por entorno** (Sección 25.6: "umbrales de rate limiting" en la especificación de Operación); los valores aquí son los iniciales de referencia.
4. **El rate limiting no sustituye la autenticación:** es una capa adicional; la autorización (roles + RLS + capacidades) se evalúa siempre.

### 3.3. Detección de anomalías (Sección 17.4)

Señales monitorizadas (pipeline de detección en el `CMP Worker` + análisis de logs de acceso):

| Señal | Fuente | Umbral inicial |
|---|---|---|
| Fuerza bruta de login/MFA | Fallos de autenticación por IP/`email_hash` (Doc 04, Sección 3.1) | > 5 fallos/min por IP o > 10 por cuenta en 15 min |
| Reuso de Refresh Tokens rotados | Identity (Doc 04, Sección 3.3): un token ya rotado usado de nuevo = robo de token | Cualquier uso (señal crítica inmediata) |
| Fallos repetidos de firma HMAC | Verificación de webhooks (Doc 10, Sección 5.1) | > 10 fallos/hora por endpoint |
| Acceso cruzado entre tenants | `404`/`403` RLS repetidos del mismo actor sobre empresas distintas (Doc 03, Sección 4.3) | > 20 intentos/hora |
| Uso anómalo de `app.bypass_rls` | Auditoría (Doc 11, Sección 5) | Cualquier uso fuera del runbook autorizado |
| Lecturas anómalas de secretos | Auditoría del Secret Manager | Acceso desde componente equivocado o volumen inusual |
| Rotura de cadena de auditoría | `AuditChainVerificationJob` (Doc 11, Sección 4.3) | Cualquier rotura = incidente crítico inmediato |
| Corrupción de documentos | `DocumentIntegrityReconciliationJob` (Doc 12, Sección 4.5) | Cualquier divergencia de SHA-256 |

Reglas de detección:

1. **Las señales se evalúan en streaming** sobre eventos de auditoría y logs estructurados (sin PII, Sección 17.1); los umbrales son configurables (Sección 25.6).
2. **Alertas** (Sección 17.4): las señales disparan notificación a CMP Admin (Sección 15.1) y, según severidad, apertura automática de incidente (Sección 4.2).
3. **Correlación:** todas las señales portan `correlationId` (Doc 09, Sección 6.3) para reconstruir la cadena de un ataque a través de API, Worker y logs.

### 3.4. Respuesta automatizada ante amenazas e invariante de contención (Sección 17.4)

La Sección 17.4 exige respuesta automatizada ante amenazas y prohíbe suspensiones indiscriminadas de clientes. La **invariante crítica de contención**:

> **Toda respuesta automatizada debe acotar el radio de impacto al actor o credencial específica que presenta la anomalía. Está prohibido suspender indiscriminadamente empresas cliente completas (`Company`) por tráfico anómalo externo.**

| Amenaza detectada | Respuesta automatizada (acotada) | Prohibido |
|---|---|---|
| Fuerza bruta de login/MFA | Rate-limit estricto a la IP/`email_hash` atacada; bloqueo temporal de la **sesión** o del intento, no de la empresa | Suspender la `Company` del usuario atacado |
| Reuso de Refresh Token rotado (robo de token) | Revocación de la **sesión** afectada (Doc 04, Sección 3.3) + evento `SessionRevoked` (Push Revocation, Doc 10) + incidente | Suspender la empresa del usuario legítimo |
| Fallos repetidos de firma HMAC | Bloqueo temporal del **endpoint** de webhook afectado + incidente; los demás endpoints del producto siguen operando | Suspender el producto o la empresa completa |
| Acceso cruzado entre tenants reiterado | Bloqueo de la **sesión/credencial** del actor + incidente; el resto de usuarios de su empresa sigue operando | Suspender la empresa del actor |
| Credencial M2M comprometida | Revocación inmediata de **esa credencial** (Doc 09, Sección 3.3) + incidente | Revocar todas las credenciales del producto |
| Uso anómalo de `app.bypass_rls` | Bloqueo de la sesión + incidente crítico (Doc 11, Sección 5) | — |
| Tráfico anómalo externo (DDoS, scraping) | Rate limiting / desafío en el edge; **jamás suspensión de empresas** | Suspender `Company` por tráfico externo |

Reglas de la respuesta automatizada:

1. **Acotar el radio de impacto** (Sección 17.4: "limitar el impacto"): la unidad mínima de contención es la **sesión**, la **credencial** o el **actor específico** (IP/`ClientId`/`UserId`); nunca la empresa completa por tráfico anómalo externo.
2. **Prohibición de suspensiones indiscriminadas** (Sección 17.4: "evitar suspensiones indiscriminadas de clientes"): ninguna respuesta automática suspende una `Company`; la suspensión de una empresa por seguridad exige decisión humana de CMP Admin con incidente asociado (Sección 4).
3. **Escalamiento a incidente:** toda respuesta automatizada crea o actualiza un `SecurityIncident` (Sección 4) con la evidencia de la detección; las acciones automáticas quedan registradas en el `Timeline`.
4. **Falsos positivos:** la contención es reversible (desbloqueo de sesión/IP por CMP Admin); la revocación de credenciales exige re-rotación (Doc 09, Sección 3.3), no suspensión de clientes.

---

## 4. Modelo de dominio y gestión integral de incidentes de seguridad (Sección 18)

### 4.1. Agregado `SecurityIncident`

```csharp
// Cmp.Modules.SecurityIncidents.Domain/SecurityIncident.cs
namespace Cmp.Modules.SecurityIncidents.Domain;

public enum IncidentSeverity { Low, Medium, High, Critical }

public enum IncidentStatus
{
    Detectado,        // Detectado (apertura, automática o manual)
    EnInvestigacion,  // En investigación (asignado a un responsable)
    EnMitigacion,     // En mitigación (acciones de contención en curso)
    Resuelto,         // Mitigado y verificado
    Cerrado           // Cerrado con lecciones aprendidas
}

public enum IncidentSource
{
    AutomatedDetection,        // Pipeline de detección de anomalías (Sección 3.3)
    AuditChainVerification,    // Rotura de cadena de auditoría (Doc 11, Sección 4.3)
    DocumentIntegrityCheck,    // Corrupción SHA-256 en bucket (Doc 12, Sección 4.5)
    ManualReport               // Reporte manual (usuario, admin, externo)
}

/// <summary>Incidente de seguridad (Sección 18): severidad, responsable, cronología,
/// acciones, evidencias, seguimiento e historial. Los incidentes se conservan de forma
/// permanente (Sección 18.1) y se diferencian de los errores operativos de integración.</summary>
public sealed class SecurityIncident
{
    public Guid IncidentId { get; }               // UUID v7 (Sección 24.1)
    public string Title { get; }                  // título sin PII (Sección 14)
    public IncidentSeverity Severity { get; }     // Low | Medium | High | Critical
    public IncidentStatus Status { get; }         // Detectado | EnInvestigacion | EnMitigacion | Resuelto | Cerrado
    public IncidentSource Source { get; }         // origen de la detección
    public Guid? AffectedCompanyId { get; }       // nullable (incidentes de plataforma)
    public Guid? AssignedToUserId { get; }        // responsable (Sección 18)
    public DateTimeOffset DetectedAt { get; }     // UTC (Sección 23.5)
    public DateTimeOffset? ResolvedAt { get; }
    public DateTimeOffset? ClosedAt { get; }
    public IReadOnlyList<IncidentTimelineEntry> Timeline => _timeline;   // cronología append-only
    public IReadOnlyList<string> ActionsTaken => _actions;               // acciones registradas
    public IReadOnlyList<Guid> EvidenceDocumentIds => _evidence;         // IncidentEvidence (Doc 12)

    public static SecurityIncident Open(
        string title, IncidentSeverity severity, IncidentSource source,
        Guid? affectedCompanyId, TimeProvider clock) { /* ... */ }

    public void AssignTo(Guid userId) { /* ... */ }
    public void StartInvestigation() { /* Detectado → EnInvestigacion */ }
    public void StartMitigation(string action) { /* EnInvestigacion → EnMitigacion */ }
    public void Resolve(string actionsTaken) { /* EnMitigacion → Resuelto */ }
    public void Close(string followUpNotes) { /* Resuelto → Cerrado (post-mortem) */ }
    public void AddTimelineEntry(string entry, Guid actorId) { /* append-only */ }
    public void AttachEvidence(Guid documentId) { /* IncidentEvidence, Doc 12 */ }
}

public sealed record IncidentTimelineEntry(
    Guid EntryId,               // UUID v7
    DateTimeOffset OccurredAt,  // UTC
    Guid ActorId,               // UUID v7 (humano o proceso)
    string Entry);              // descripción sin PII ni datos restringidos
```

Reglas del agregado:

1. **Campos obligatorios por incidente** (Sección 18): severidad, responsable (`AssignedToUserId`), cronología (`Timeline` append-only), acciones (`ActionsTaken`), evidencias (`EvidenceDocumentIds` → `IncidentEvidence` en Documents, Doc 12), seguimiento (SLA por severidad) e historial completo.
2. **`Timeline` es append-only:** cada entrada (detección, transición, acción, resolución) se agrega y jamás se modifica; el historial completo es la evidencia del manejo del incidente (Sección 18: "cronología, acciones, evidencias, seguimiento, historial").
3. **`Title` y entradas de timeline sin PII ni datos restringidos** (Secciones 14 y 17.1): describen la amenaza con identificadores técnicos (UUID v7, IPs, hashes de sesión truncados); el sanitizador del Doc 11 (Sección 3.1) aplica.
4. **`AffectedCompanyId` nullable:** la mayoría de incidentes son de plataforma; cuando afecta a una empresa, se registra para el seguimiento (sin que la respuesta automática la suspenda, Sección 3.4).
5. **`EvidenceDocumentIds`** referencia documentos `IncidentEvidence` en `cmp_documents` (Doc 12, Sección 4.3): conservación según obligaciones aplicables (Sección 18.1).

### 4.2. Diagrama de estados y fuentes de detección

```mermaid
stateDiagram-v2
    [*] --> Detectado : Detección automática / verificación de cadena / integridad / reporte manual
    Detectado --> EnInvestigacion : Asignación de responsable (CMP Admin)
    Detectado --> Cerrado : Falso positivo documentado (con post-mortem)
    EnInvestigacion --> EnMitigacion : Plan de contención aprobado
    EnInvestigacion --> Resuelto : Falso positivo confirmado (documentado)
    EnMitigacion --> Resuelto : Contención verificada
    Resuelto --> Cerrado : Post-mortem y lecciones aprendidas
    Cerrado --> [*]
    note right of Detectado
        Apertura automática: rotura de cadena (Doc 11),
        corrupción SHA-256 (Doc 12), robo de token (Doc 04),
        respuesta automatizada (Sección 3.4).
        Apertura manual: CMP Admin (canal de soporte, reporte externo).
    end note
    note right of Resuelto
        Resuelto ≠ Cerrado: Resuelto = amenaza contenida;
        Cerrado exige post-mortem con acciones preventivas.
    end note
```

Reglas del ciclo de vida:

1. **Transiciones controladas:** `Detectado → EnInvestigacion → EnMitigacion → Resuelto → Cerrado` (Sección 18), con responsable asignado en cada estado y transición registrada en el `Timeline` (append-only). `Detectado → Cerrado` solo para falsos positivos documentados.
2. **Severidad:** `Low` (anomalía contenida, sin exposición), `Medium` (exposición limitada o intento repetido), `High` (compromiso de credencial o acceso cruzado confirmado), `Critical` (rotura de cadena de auditoría, exfiltración de PII, tampering de documentos). `Critical` notifica de inmediato a CMP Admin (Sección 15.1) y bloquea la purga de auditoría (Doc 11, Sección 6.2).
3. **Responsable obligatorio:** todo incidente tiene `AssignedToUserId` desde `EnInvestigacion` (Sección 18: "responsable"); la reasignación queda en el `Timeline`.
4. **Evidencias:** `EvidenceDocumentIds` referencia documentos `IncidentEvidence` en `cmp_documents` (Doc 12, Sección 4.3): capturas, logs exportados (sin datos restringidos, Sección 17.1), informes forenses; la evidencia se conserva según su naturaleza (Sección 18.1).

### 4.3. Distinción formal: incidente de seguridad vs. error operativo de integración

La Sección 18 exige diferenciar los incidentes de seguridad de los errores operativos de integración. La distinción es estructural, no semántica:

| Aspecto | **Incidente de Seguridad** (`cmp_security_incidents`) | **Error operativo de integración** (`cmp_events.dead_letter_messages`, Doc 10) |
|---|---|---|
| Naturaleza | Amenaza a la confidencialidad, integridad o disponibilidad | Fallo técnico de entrega de eventos (red, contrato, configuración) |
| Origen | Detección de anomalías, rotura de cadena, corrupción de documentos, reporte manual | Reintentos agotados o errores permanentes de webhook (Doc 10, Sección 5.5) |
| Tabla | `cmp_security_incidents` | `cmp_events.dead_letter_messages` |
| Severidad | Low–Critical; implica respuesta de seguridad | Implica reprocesamiento operativo, no respuesta a amenazas |
| Retención | **Permanente** (Sección 18.1) | Según política de eventos (Doc 10, Sección 5.5) |
| Actor | CMP Admin / respuesta automatizada | CMP Admin (reprocesamiento operativo) |
| Ejemplo | Rotura de hash de auditoría, robo de token, acceso cruzado | Webhook con `410 Gone` tras retirar un endpoint |

Reglas de la distinción:

1. **Un fallo de webhook no es un incidente de seguridad** (Sección 18: "los incidentes se diferenciarán de errores operativos de integración"): los errores de entrega viven en la Dead Letter de Events (Doc 10, Sección 5.5) con su panel y reprocesamiento propios.
2. **La escalada es unidireccional:** un error operativo puede *evidenciar* un incidente (p. ej., fallos HMAC masivos = ataque), pero la clasificación la hace la detección (Sección 3.3): la señal abre incidente, la Dead Letter sigue su ciclo operativo.
3. **Esquemas y módulos separados:** `cmp_security_incidents` (esquema `cmp_security_incidents`) vs. `cmp_events.dead_letter_messages` (Doc 02); ningún flujo convierte uno en otro automáticamente.

### 4.4. Política de retención inmutable (Sección 18.1)

| Elemento | Retención | Reglas |
|---|---|---|
| Logs de seguridad | **90 días** (Sección 18.1) | Logs de acceso, detección y respuesta automatizada; purga automática al vencer; la purga se audita |
| Registros de incidentes | **Conservación permanente** (Sección 18.1) | `cmp_security_incidents` y su `Timeline` jamás se purgan; append-only |
| Evidencias asociadas | Según su naturaleza y obligaciones aplicables (Sección 18.1) | `IncidentEvidence` en Documents (Doc 12): conservación conforme a obligaciones aplicables (Sección 25.5); eliminación física solo con autorización especial (Doc 12, Sección 4.3) |
| Auditoría | Configuración independiente (Sección 18.1) | Las políticas de `cmp_audit` (Doc 11, Sección 6.2) no dependen de las de seguridad |

Reglas de retención:

1. **Incidentes permanentes** (Sección 18.1: "conservación permanente"): los registros de incidentes nunca se purgan ni se anonimizan; son el historial forense de la plataforma.
2. **Logs de seguridad 90 días** (Sección 18.1): los logs operativos de seguridad (accesos, señales, respuestas automáticas) se purgan a los 90 días; los **incidentes** que de ellos derivan son permanentes (la evidencia relevante se extrae al incidente antes de la purga).
3. **Evidencias según su naturaleza** (Sección 18.1): las evidencias documentales (Doc 12, `IncidentEvidence`) se conservan según las obligaciones aplicables (Sección 25.5); su eliminación sigue la política de Doc 12 (autorización especial).
4. **Independencia de la auditoría** (Sección 18.1): la política de auditoría (Doc 11, Sección 6.2) mantiene su configuración independiente de la retención de logs de seguridad.

---

## 5. Contrato público (`ISecurityIncidentsApi`), endpoints REST y matriz de pruebas

### 5.1. Contrato público `ISecurityIncidentsApi`

```csharp
// Cmp.Modules.SecurityIncidents.PublicApi/ISecurityIncidentsApi.cs
namespace Cmp.Modules.SecurityIncidents.PublicApi;

/// <summary>Contrato público en memoria del módulo SecurityIncidents (Doc 01, Sección 4.2).
/// Consumido por Audit (rotura de cadena), Documents (corrupción SHA-256 en S3) e Identity
/// (detección de robo de tokens). La operación viaja por los endpoints REST (Sección 5.2).</summary>
public interface ISecurityIncidentsApi
{
    /// <summary>Abre (o deduplica) un incidente desde una detección automática.
    /// Idempotente por (source, dedupeKey) dentro de una ventana: la misma señal
    /// recurrente actualiza el incidente abierto en lugar de crear uno nuevo.</summary>
    Task<Guid> OpenAsync(SecurityIncidentDraft draft, CancellationToken ct = default);

    /// <summary>Registra una entrada en el timeline de un incidente (append-only).</summary>
    Task AddTimelineEntryAsync(Guid incidentId, string entry, Guid actorId, CancellationToken ct = default);

    /// <summary>Incidentes abiertos (para dashboard y notificaciones, Sección 15.1).</summary>
    Task<IReadOnlyList<SecurityIncidentSummaryDto>> GetOpenIncidentsAsync(CancellationToken ct = default);

    /// <summary>Estado de un incidente por su identificador.</summary>
    Task<SecurityIncidentSummaryDto?> GetIncidentAsync(Guid incidentId, CancellationToken ct = default);
}

public sealed record SecurityIncidentDraft(
    string Title,                    // sin PII ni datos restringidos (Secciones 14 y 17.1)
    IncidentSeverity Severity,
    IncidentSource Source,
    Guid? AffectedCompanyId,
    string DetectionDetail);         // evidencia técnica de la detección (sin secretos)

public sealed record SecurityIncidentSummaryDto(
    Guid IncidentId, string Title, string Severity, string Status, string Source,
    Guid? AffectedCompanyId, Guid? AssignedToUserId,
    DateTimeOffset DetectedAt, DateTimeOffset? ResolvedAt, DateTimeOffset? ClosedAt);
```

Consumidores:

| Consumidor | Uso |
|---|---|
| `Audit` (Doc 11, Sección 4.3) | `OpenAsync` con `Source = AuditChainVerification` ante hash roto o salto de secuencia (incidente crítico) |
| `Documents` (Doc 12, Sección 4.5) | `OpenAsync` con `Source = DocumentIntegrityCheck` ante divergencia de SHA-256 en el bucket o huérfanos |
| `Identity` (Doc 04, Sección 3.3) | `OpenAsync` con `Source = AutomatedDetection` ante reuso de Refresh Token rotado (robo de token) |
| `Events` (Doc 10) | Señales de fallos HMAC masivos (Sección 3.3) escalan a incidente vía `OpenAsync` |

Reglas del contrato:

1. **Puerto de apertura automática:** los módulos detectores (Audit, Documents, Identity, Events) abren incidentes vía `ISecurityIncidentsApi` sin conocer la infraestructura (Doc 01, Sección 4.4); la deduplicación por `(source, dedupeKey)` evita tormentas de incidentes idénticos.
2. **Sin datos restringidos en el contrato** (Sección 17.1): `DetectionDetail` y `Title` se sanitizan (Doc 11, Sección 3.1); jamás contienen tokens, secretos ni claves.
3. **Verificación de arquitectura:** ningún módulo distinto de SecurityIncidents referencia las tablas de `cmp_security_incidents` directamente (Doc 01, Sección 4.5).

### 5.2. Endpoints REST

Expuestos mediante `MapSecurityIncidentsEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.SecurityIncidents.Infrastructure` (Doc 01, Sección 4.1). **Todos los endpoints son exclusivos de `CMP Admin`** (Sección 18); toda operación se audita (categoría `Security`).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/security/incidents` | CMP Admin | `200` cola de incidentes (filtros: severidad, estado, empresa, rango temporal) | `403` |
| `GET` | `/api/v1/security/incidents/{id}` | CMP Admin | `200` incidente con timeline y evidencias | `403`, `404` |
| `POST` | `/api/v1/security/incidents` | CMP Admin (reporte manual) | `201` + `IncidentId` | `400` (título/severidad inválidos), `403` |
| `POST` | `/api/v1/security/incidents/{id}/assign` | CMP Admin | `200` responsable asignado | `403`, `409` |
| `POST` | `/api/v1/security/incidents/{id}/start-investigation` | CMP Admin | `200` `EnInvestigacion` | `403`, `409` |
| `POST` | `/api/v1/security/incidents/{id}/start-mitigation` | CMP Admin | `200` `EnMitigacion` + acción registrada | `403`, `409` |
| `POST` | `/api/v1/security/incidents/{id}/resolve` | CMP Admin | `200` `Resuelto` + acciones | `403`, `409` |
| `POST` | `/api/v1/security/incidents/{id}/close` | CMP Admin | `200` `Cerrado` (post-mortem obligatorio) | `400` (sin post-mortem), `403`, `409` |
| `POST` | `/api/v1/security/incidents/{id}/timeline` | CMP Admin | `201` entrada de cronología (append-only) | `403`, `404` |
| `POST` | `/api/v1/security/incidents/{id}/evidence` | CMP Admin | `200` evidencia adjunta (`IncidentEvidence`, Doc 12) | `403`, `404` |
| `GET` | `/api/v1/security/detection-signals` | CMP Admin | `200` señales activas y umbrales | `403` |

Notas:

- **Exclusivo de CMP Admin** (Sección 18): ningún rol de empresa accede a incidentes; los incidentes con `AffectedCompanyId` se comunican a la empresa por el canal de notificaciones (Sección 15.1), no por acceso directo.
- **Ningún endpoint expone datos restringidos** (Sección 17.1): ni tokens, ni secretos, ni claves; las evidencias se adjuntan como documentos (Doc 12) con su pipeline de validación.
- **Toda operación queda auditada** (Sección 14) y el `Timeline` es append-only.

### 5.3. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Ciclo de vida completo | `Detectado → EnInvestigacion → EnMitigacion → Resuelto → Cerrado` con timeline completo |
| U2 | Transición inválida | `Detectado → Resuelto` sin investigación → rechazada (salvo falso positivo documentado) |
| U3 | Timeline append-only | Ninguna entrada se modifica ni elimina; cada transición queda registrada |
| U4 | Severidad Critical notifica | Incidente `Critical` → notificación inmediata a CMP Admin (Sección 15.1) |
| U5 | Título/timeline sin PII ni secretos | Texto con token/email → rechazo del sanitizador (Doc 11, Sección 3.1) |
| U6 | Deduplicación de detecciones | Señal repetida dentro de la ventana actualiza el incidente abierto, no crea uno nuevo |
| U7 | Redactor de telemetría | Intento de loguear un token/clave → valor redactado; defecto bloqueante en CI (Sección 17.1) |
| U8 | Retención de logs 90 días | Purga automática al vencer; incidentes derivados permanecen |
| U9 | Incidentes permanentes | Ninguna operación de purga afecta `cmp_security_incidents` |
| U10 | Responsable obligatorio | `StartInvestigation` sin `AssignedToUserId` → rechazado |

**Pruebas de integración (Testcontainers: PostgreSQL real con RLS):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Contención acotada: fuerza bruta | Rate-limit a la IP/`email_hash` y bloqueo de sesión; **la empresa del usuario NO se suspende** (invariante, Sección 3.4) |
| I2 | Reuso de Refresh Token rotado | Sesión revocada (Doc 04, Sección 3.3) + `SessionRevoked` (Doc 10) + incidente automático; empresa operativa |
| I3 | Registro automático desde rotura de cadena | `AuditChainVerificationJob` detecta hash roto → incidente `Critical` con `Source = AuditChainVerification` (Doc 11, Sección 4.3) |
| I4 | Registro automático desde corrupción de documentos | Divergencia SHA-256 en bucket → incidente con `Source = DocumentIntegrityCheck` (Doc 12, Sección 4.5) |
| I5 | Conservación permanente de incidentes | Purga simulada de logs a 90 días → incidentes y timeline intactos (Sección 18.1) |
| I6 | Bloqueo de datos restringidos en logs | Payload con token/clave → redactado en logs y trazas OTel; jamás en claro (Sección 17.1) |
| I7 | Respuesta automatizada a fuerza bruta | IP/`email_hash` limitada con `429` + `Retry-After`; sesión bloqueada; empresa operativa |
| I8 | Reuso de Refresh Token rotado | Sesión revocada + `SessionRevoked` (Push Revocation) + incidente; resto de sesiones del usuario intactas |
| I9 | Credencial M2M comprometida | Revocación de esa credencial (Doc 09); las demás credenciales del producto siguen operando |
| I10 | Fallos HMAC masivos | Endpoint bloqueado temporalmente + incidente; demás endpoints operativos; Dead Letter sigue su ciclo |
| I11 | Acceso cruzado entre tenants reiterado | Sesión/credencial del actor bloqueada + incidente; resto de usuarios de su empresa sin impacto |
| I12 | Uso anómalo de `app.bypass_rls` | Incidente crítico automático (Doc 11, Sección 5) |
| I13 | Rate limiting multinivel | `429` + `Retry-After` por IP+`email_hash` (públicos), `ClientId` (M2M), `UserId`/`CompanyId` (autenticados) |
| I14 | Cabeceras de seguridad | HSTS, CSP, nosniff, X-Frame-Options presentes en todas las respuestas |
| I15 | WAF bloquea OWASP Top 10 | Payloads de inyección/XSS/SSRF bloqueados en el edge; intento registrado |
| I16 | Rotación sin downtime de claves ES256 | Firma con `kid` nuevo + verificación dual durante la ventana; cero fallos de autenticación |
| I17 | Rotación de secretos HMAC de webhooks | Doble verificación por `X-CMP-Key-Id` durante la ventana (Doc 10, Sección 5.1) |
| I18 | Mínimo privilegio de secretos | `Cmp.Api` no puede leer secretos del Worker y viceversa; acceso auditado |
| I19 | Datos restringidos jamás en auditoría | Barrido de `cmp_audit`: ningún token/clave/secret en `before_state`/`after_state` (Doc 11) |
| I20 | Incidente permanente tras purga de logs | Logs de seguridad purgados a 90 días; incidentes y evidencias extraídas intactos |
| I21 | Distinción incidente vs. Dead Letter | Webhook `410 Gone` → Dead Letter (sin incidente); fallos HMAC masivos → incidente |
| I22 | Solo CMP Admin accede | Company Admin / Company User → `403`; acceso auditado |
| I23 | Evidencia adjunta a incidente | `IncidentEvidence` en Documents (Doc 12) referenciada y verificable por SHA-256 |
| I24 | Post-mortem obligatorio para cerrar | `Close` sin notas de post-mortem → `400`; con post-mortem → `Cerrado` |

**Criterios de aceptación generales:**

- Las pruebas de contención acotada (I1, I2, I9), registro automático desde rotura de cadena (I3), conservación permanente de incidentes (I5, I9) y bloqueo de datos restringidos en logs (U7) son **bloqueantes en CI/CD** (Sección 22.3).
- Ninguna respuesta automatizada suspende una `Company` (Sección 17.4); la unidad de contención es la sesión, la credencial o el actor específico.
- Ningún dato `Restringido` aparece en logs, trazas OTel ni mensajes de error (Sección 17.1); verificado en CI y en runtime.
- Los incidentes se conservan de forma permanente (Sección 18.1) y se diferencian estructuralmente de los errores operativos de integración (Sección 18).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 17.1 Cuatro niveles de clasificación; secretos = Restringida; nunca en logs | Sección 2.1 |
| 17.2 Secretos: desarrollo vs. producción; control por componente; rotación, revocación, auditoría | Secciones 2.2, 2.3 |
| 17.3 TLS, cifrado de discos/respaldos/campos sensibles, claves independientes, hashing de contraseñas | Sección 2.4 |
| 17.4 Authn/authz, rate limiting, WAF, OWASP Top 10, DDoS, detección de anomalías, alertas, respuesta automatizada | Sección 3 |
| 17.4 Respuestas automáticas limitan impacto; sin suspensiones indiscriminadas | Sección 3.4 |
| 18 Sistema integral de incidentes; estados; severidad, responsable, cronología, acciones, evidencias, seguimiento, historial | Secciones 4.1, 4.2 |
| 18 Incidentes diferenciados de errores operativos de integración | Sección 4.3 |
| 18.1 Logs 90 días; incidentes permanentes; evidencias según naturaleza; auditoría independiente | Sección 4.4 |
| 25.6 Umbrales de rate limiting; política de respuesta automática | Secciones 3.2, 3.4 |
| 15.1 Notificaciones de seguridad a CMP Admin | Secciones 3.3, 4.2 |
| 14 Sin PII en logs; referencia por UUID v7 | Secciones 2.1, 4.1 |
| 23.5 UTC estricto (`DetectedAt`, timeline) | Sección 4.1 |
| 24.1 UUID v7 no reutilizados | Sección 4.1 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 15 de la Sección 26 (Operación e infraestructura), desarrollado en el Documento 15.

---

**Fin de la Especificación de Arquitectura N.º 14 — CMP v0.2.1**
