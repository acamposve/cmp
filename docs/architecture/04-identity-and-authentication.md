# CMP — Identity y Autenticación

**Especificación de Arquitectura N.º 04**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–03 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 4 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Modelo de dominio y criptografía de identidad
3. Flujos de autenticación, MFA y cambio de contexto
4. JWT contextuales, gestión de sesiones y cuenta break-glass
5. Invitaciones, recuperación de contraseña y contratos
6. Endpoints REST y matriz de pruebas
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño completo del módulo **Identity** (`Cmp.Modules.Identity`), conforme a las Secciones 6, 7.1, 11.7, 14 y 25.2 de la constitución v0.2.1 y a los Documentos 01–03 (Aprobados). Cubre:

- Modelo de dominio y criptografía de identidad (PII, Crypto-Shredding, hashing).
- Flujos de autenticación, MFA e intercambio de contexto.
- Estructura de JWT contextuales, gestión de sesiones y cuenta break-glass.
- Invitaciones, recuperación de contraseña, contratos públicos y pruebas.

Este documento **no** define: la política de autorización y permisos (Doc 05, Authorization), los endpoints de gestión de empresas (Doc 03) ni la distribución de webhooks (Doc del módulo Events).

---

## 2. Modelo de dominio y criptografía de identidad (`Cmp.Modules.Identity.Domain`)

### 2.1. Agregados y entidades

```csharp
// Cmp.Modules.Identity.Domain/GlobalUser.cs
public sealed class GlobalUser : AggregateRoot
{
    public UserId Id { get; private set; }                    // UUID v7, único en plataforma (Sección 6.2)
    public EmailAddress Email { get; private set; }           // VO; persistencia cifrada (Sección 2.2)
    public PasswordHash PasswordHash { get; private set; }    // Argon2id (Sección 2.4)
    public UserStatus Status { get; private set; }            // Active | Deactivated
    public MfaEnrollmentState MfaEnrollmentState { get; private set; } // None | Partial | Complete

    public IReadOnlyCollection<UserMfaFactor> MfaFactors => _mfaFactors;
    public IReadOnlyCollection<CompanyMembership> Memberships => _memberships;

    public static GlobalUser Register(EmailAddress email, PasswordHash password) { /* ... */ }
    public void EnrollMfaFactor(UserMfaFactor factor) { /* ... */ }
    public void Deactivate(string reason) { /* ... */ }       // revoca sesiones (Sección 6.6)
}

// Cmp.Modules.Identity.Domain/CompanyMembership.cs
public sealed class CompanyMembership : Entity
{
    public CompanyMembershipId Id { get; private set; }
    public UserId UserId { get; private set; }                // FK interna → GlobalUser
    public CompanyId CompanyId { get; private set; }          // referencia lógica → cmp_companies
    public MembershipStatus Status { get; private set; }      // Active | Suspended | Revoked
}

// UserSession (sesión base global, Sección 6.3), RefreshToken (un solo uso, Sección 2.4 de este doc),
// UserMfaFactor (Totp | WebAuthn | EmailCode) e Invitation (Sección 7.1) completan el agregado raíz.
```

Reglas de los agregados:

- `GlobalUser` es la raíz: concentra credenciales, sesiones base y factores MFA (Sección 6.2). `CompanyMembership` es una entidad hija con `CompanyId` lógico (sin FK física, Doc 02, Sección 3.2).
- La sesión base y el Refresh Token pertenecen al `GlobalUser`; los Access Tokens son contextuales (Sección 6.3).
- `Invitation` es multi-tenant (`company_id NOT NULL`, RLS estricta, Doc 02, Sección 3.2).

### 2.2. Protección PII y Crypto-Shredding

| Mecanismo | Diseño |
|---|---|
| Cifrado de PII | `email_ciphertext` y `display_name_ciphertext` se cifran con **AES-256-GCM** usando una **clave individual por usuario**, generada aleatoriamente al crear el `GlobalUser` y custodiada en el Secret Manager bajo el identificador `email_key_id` / `display_name_key_id`. La BD nunca almacena la clave, solo su referencia. |
| Búsqueda sin exponer PII | `email_hash = HMAC-SHA256(email_normalizado, pepper)` donde `pepper` es una clave de sistema de 32 bytes en Secret Manager, rotable. El HMAC es determinista (permite unicidad y búsqueda por igualdad) pero **resistente a ataques de diccionario**: sin el pepper no es posible precomputar hashes de correos candidatos. |
| Borrado criptográfico | Al ejecutarse una solicitud de eliminación (Sección 16.2), se **destruye la clave individual del usuario** en el Secret Manager. Efecto exacto: `email_ciphertext`, `display_name_ciphertext` y los factores MFA cifrados quedan irrecuperablemente indescifrables; el registro `users` se conserva como tumba (`status = Deactivated`, PII = null tras purga de columnas). `cmp_audit.audit_entries` **no se toca**: solo contiene `actor_id` (UUID) y nunca PII, por lo que el encadenamiento de hashes permanece intacto (Sección 14). |
| Alcance | La destrucción de la clave individual es irreversible y se audita; el `email_hash` se conserva para prevenir re-registro si la política lo exige, o se elimina junto con la clave si la solicitud es de anonimización total. |

### 2.3. Hashing de credenciales y tokens

| Dato | Algoritmo | Parámetros |
|---|---|---|
| Contraseñas | **Argon2id** (OWASP): memoria 19 MiB, iteraciones 2, paralelismo 1; salt aleatorio de 16 bytes por usuario; salida codificada PHC | Sección 25.2 (parámetros exactos definidos aquí) |
| Refresh Tokens | **SHA-256** del token opaco (256 bits aleatorios); en BD solo el hash | Sección 6.3 |
| Códigos de invitación | **SHA-256** del token opaco de un solo uso | Sección 7.1 |
| Códigos MFA `EmailCode` | Generación CSPRNG de 6 dígitos, expiración corta (≤ 5 min), límite de intentos, invalidación del código anterior | Sección 6.4 |

> Argon2id se selecciona por ser la recomendación OWASP vigente para almacenamiento de contraseñas (resistente a GPU/ASIC). Los parámetros se revisan anualmente; un aumento de parámetros no requiere migración (re-hash en próximo login).



---

## 3. Flujos de autenticación, MFA y cambio de contexto

### 3.1. Flujo 1 — Login y evaluación de MFA (inscripción vs. exigencia)

```mermaid
sequenceDiagram
    participant FE as Frontend
    participant API as CMP API (Identity)
    participant IDP as GlobalUser (agregado)
    participant SM as Secret Manager
    participant PG as PostgreSQL

    FE->>API: POST /api/v1/auth/login {email, password}
    API->>PG: Busca GlobalUser por email_hash (HMAC)
    API->>API: Verifica Argon2id(password)
    API->>SM: Resuelve pepper (HMAC) y claves individuales
    API-->>FE: 200 {session_id, memberships[], mfa_enrollment_state}

    FE->>API: POST /api/v1/auth/select-context {company_id | "platform-admin"}
    API->>API: 1. Valida CompanyMembership Active + Company Active
    API->>API: 2. Evalúa política de exigencia MFA del contexto (Sección 6.2/6.4)
    alt Contexto CMP Admin
        API->>API: Exige TOTP o WebAuthn (email prohibido)
    else Empresa cliente
        API->>API: Evalúa política MFA de empresa y rol (Totp | WebAuthn | EmailCode)
    end
    alt Factor compatible enrolado
        API->>FE: Desafío MFA (challenge)
        FE->>API: Verificación del factor
        API-->>FE: 200 {access_token (10 min), refresh_token}
    else Sin factor compatible
        API-->>FE: 200 {mfa_enrollment_token (restringido, TTL corto)}
        Note over FE,API: Solo permite enrolar el factor exigido;<br/>no emite Access Token contextual hasta completar
    end
```

Reglas del flujo:

1. **Inscripción vs. exigencia:** la inscripción de factores pertenece al `GlobalUser`; la exigencia se evalúa al seleccionar el contexto (Sección 6.2/6.4).
2. Si el contexto exige MFA y no existe factor compatible enrolado, se emite un **token restringido de MFA Enrollment Required** (scope `mfa_enrollment`, TTL ≤ 5 min, un solo propósito) antes de emitir el Access Token contextual.
3. `EmailCode` solo es válido para empresas cliente con la política habilitada; nunca para CMP Admin (Sección 6.4).
4. Cada intento fallido de MFA se audita y cuenta contra el límite de intentos; el código anterior se invalida al solicitar uno nuevo.

### 3.2. Flujo 2 — Intercambio de contexto de empresa

```mermaid
sequenceDiagram
    participant FE as Frontend
    participant API as CMP API
    participant ID as Identity (Application)
    participant CO as ICompaniesApi (PublicApi)
    participant PG as PostgreSQL

    FE->>API: POST /api/v1/auth/switch-context {target_company_id}
    Note over API: Autenticado con sesión global activa (Refresh Token válido)
    API->>PG: Busca CompanyMembership(user, target_company)
    API->>CO: GetStatusAsync(target_company)
    CO-->>API: Estado de la empresa destino
    alt Membresía Active y empresa Active
        API->>API: Evalúa política MFA de la empresa destino (step-up)
        alt Step-up requerido y no satisfecho
            API-->>FE: 403 {mfa_step_up_required, mfa_enrollment_token?}
        else Step-up satisfecho o no requerido
            API->>API: Emite nuevo Access Token contextual (company_id = B)
            API-->>FE: 200 {access_token, expires_in}
        end
    else Membresía o empresa no Active
        API-->>FE: 403 Forbidden
    end
```

Reglas del flujo:

- No se reingresan credenciales: la sesión global y el Refresh Token siguen vigentes (Sección 6.3).
- Se valida que la `CompanyMembership` esté `Active` y la empresa destino `Active` (no `Suspended` ni `Deactivated`).
- Si la empresa destino exige un nivel de MFA superior aún no satisfecho en la sesión (`amr` insuficiente), se exige step-up antes de emitir el token contextual.
- El cambio de contexto se audita (Sección 14).

### 3.3. Flujo 3 — Rotación de Refresh Tokens y detección de reutilización

```mermaid
sequenceDiagram
    participant C as Cliente (Frontend/Producto)
    participant API as CMP API
    participant PG as PostgreSQL

    Note over C,PG: Emisión inicial: RT-1 (hash h1) asociado a la sesión S
    C->>API: POST /api/v1/auth/refresh {refresh_token: RT-1}
    API->>PG: Busca h(RT-1) → encontrado, no revocado
    API->>PG: Marca RT-1 como rotado (revoked_at) y emite RT-2 (misma familia)
    API-->>C: 200 {access_token, refresh_token: RT-2}

    Note over C,PG: Uso legítimo: RT-2 → RT-3 → ...

    C->>API: POST /auth/refresh {RT-1} (REUSO: ya rotado)
    API->>PG: Busca h(RT-1) → encontrado, YA ROTADO
    API->>PG: Token theft detection: revoca TODA la sesión S
    API->>API: Emite SessionRevoked (Push Revocation, Sección 11.8)
    API-->>C: 401 Unauthorized (todas las sesiones de la familia revocadas)
```

Reglas de la rotación:

- Cada Refresh Token es de **un solo uso**: al usarse, se marca rotado y se emite uno nuevo en la misma familia (`session_id`).
- Si un token ya rotado se presenta de nuevo, se asume robo de credenciales: **revocación inmediata de toda la `UserSession`** (y de sus refresh tokens), evento `SessionRevoked` con Push Revocation (Sección 11.8) y registro de auditoría de seguridad.
- Los Refresh Tokens tienen expiración (Sección 25.2) y se revocan al cerrar sesión, desactivar el usuario o revocar la sesión.

---

## 4. JWT contextuales, gestión de sesiones y cuenta break-glass

### 4.1. Estructura de claims del Access Token contextual

Duración: **10 minutos** (configurable entre 5 y 15 minutos, Sección 11.7).

| Claim | Contenido | Ejemplo |
|---|---|---|
| `sub` | `UserId` (UUID v7 del Principal Global) | `0193a1b2-...` |
| `company_id` | Empresa del contexto (ausente en tokens de CMP Admin global) | `0193c4d5-...` |
| `membership_id` | Membresía activa usada para el contexto | `0193e5f6-...` |
| `role` | Rol del usuario en el contexto | `CompanyAdministrator` |
| `amr` | Authentication Methods References de la sesión | `["pwd","totp"]` |
| `jti` | Identificador único del token (revocación puntual) | `0193f7a8-...` |
| `iss` / `aud` | Emisor y audiencia | `https://cmp...` / `cmp-api` |
| `exp` / `iat` | Expiración y emisión (UTC, Sección 23.5) | epoch |

Reglas:

- El `company_id` del claim es la única fuente de contexto para el aislamiento (Doc 03, Sección 4.1).
- `amr` permite evaluar step-up MFA en el intercambio de contexto (Sección 3.2 de este documento).
- El token no contiene PII: solo identificadores técnicos (Sección 14).

### 4.2. Firma asimétrica y JWKS

| Aspecto | Decisión |
|---|---|
| Algoritmo | **ES256 (ECDSA P-256)**: claves cortas, firma rápida, recomendación vigente. RS256 queda como alternativa documentada si un producto satélite no soporta EC. |
| Identificación de clave | Header `kid` con el identificador de la clave en rotación. |
| Publicación | JWKS en `/.well-known/jwks.json` (endpoint público, cacheable): los productos validan localmente sin consultar a CMP en cada request (Sección 11.3). |
| Rotación sin downtime | Se publica la clave nueva en JWKS **antes** de firmar con ella; la clave anterior permanece publicada hasta que todos los tokens firmados con ella expiren (≥ 15 min + margen). Los productos validan por `kid`, nunca asumen clave única. |
| Custodia | Claves privadas en Secret Manager; la rotación se audita (Sección 14). |

### 4.3. Gestión de sesiones

- Múltiples sesiones simultáneas permitidas (Sección 6.6); cada sesión pertenece al `GlobalUser` y puede abarcar múltiples contextos mediante intercambio de contexto.
- El usuario puede consultar sesiones activas, cerrar una o cerrar las demás; CMP Admin puede revocar sesiones.
- La desactivación de la cuenta o de una membresía revoca las sesiones asociadas y emite `SessionRevoked` (Push Revocation, Sección 11.8).
- Toda revocación se audita (Sección 14).

### 4.4. Cuenta de emergencia break-glass (Sección 6.7)

| Aspecto | Diseño |
|---|---|
| Propósito | Acceso de emergencia cuando el MFA de los administradores no está disponible (p. ej. pérdida masiva de dispositivos TOTP/WebAuthn). |
| Aislamiento | Flujo separado del login normal (endpoint dedicado, no visible en el portal), con política MFA propia (TOTP hardware o WebAuthn de plataforma). |
| Credenciales divididas | La contraseña se divide en dos mitades custodiadas en Secret Manager bajo acceso dual (dos custodios); ninguna persona conoce la contraseña completa. La combinación solo se ensambla en memoria durante el uso. |
| Alerta crítica | Cada uso dispara **alerta crítica inmediata** a seguridad y auditoría por canal fuera de banda (Sección 15.1) y registro de auditoría reforzado. |
| Rotación obligatoria | Tras cada uso, la contraseña se regenera y se re-fragmenta entre los custodios; un uso sin rotación posterior hace fallar la prueba de integración. |
| Ejercicios periódicos | Verificación trimestral controlada y auditada de que la cuenta funciona. |

---

## 5. Invitaciones, recuperación de contraseña y contratos

### 5.1. Flujo de invitaciones (Sección 7.1)

```mermaid
flowchart TD
    A["Company Administrator<br/>invita por email"] --> B{"¿Existe GlobalUser<br/>con ese email_hash?"}
    B -->|"No (usuario nuevo)"| C["Crea Invitation (Pending)<br/>+ email cifrado con clave individual"]
    C --> D["Usuario acepta: define credenciales<br/>→ crea GlobalUser + CompanyMembership"]
    B -->|"Sí (GlobalUser existente)"| E["Crea Invitation (Pending)<br/>sin pedir credenciales"]
    E --> F["Al aceptar: crea CompanyMembership<br/>directamente para el UserId existente"]
    D --> G["Membership Active + CompanyCreated auditado"]
    E --> G
```

Reglas:

- **Validación de límite de usuarios (Secciones 7.2 y 7.3):** al crear una invitación (`POST /api/v1/invitations`), el handler consulta el **límite vigente de usuarios de la empresa** (plan contratado) y el conteo de usuarios activos + invitaciones vigentes. Durante el período de tolerancia de 15 días se permite exceder el cupo; **tras la tolerancia se bloquean nuevas altas e invitaciones** mientras el conteo activo + invitaciones vigentes sea igual o superior al límite contratado. Cada exceso de cupo contratado emite **alerta de exceso de usuarios** (notificación transaccional obligatoria a Company Administrators, Sección 15.1) y queda auditado.
- Una sola invitación `Pending` por correo y empresa (`ux_invitations_pending`, Doc 02, Sección 4.1).
- Las invitaciones son de un solo uso, con vencimiento y cancelables (Sección 7.1).
- Para un `GlobalUser` existente, la invitación **no pide contraseña ni duplica cuenta**: crea la `CompanyMembership` directamente.
- Las invitaciones vencidas se marcan `Expired` por el Worker; las canceladas no son utilizables.

### 5.2. Recuperación de contraseña

- Recuperación autónoma mediante enlace seguro por correo con token opaco de un solo uso (SHA-256 en BD), TTL corto (Sección 6.5).
- **Cuentas `Deactivated`:** `password-recovery` y `login` ignoran/rechazan cuentas con `status = Deactivated` (incluidas las sometidas a Crypto-Shredding), manteniendo **respuesta neutra** que no revela el estado de la cuenta (mismo comportamiento que credenciales inválidas).
- Al completar el cambio de contraseña: **invalidación de todas las sesiones activas** del usuario (Sección 6.6), revocación de refresh tokens y emisión de `SessionRevoked` (Push Revocation).
- Asistencia administrativa excepcional solo vía CMP Admin, sin que Company Administrator conozca o establezca contraseñas (Sección 6.5).
- Todo el flujo se audita; los tokens de recuperación son de un solo uso y de corta duración.

### 5.3. Contrato público `IIdentityApi`

```csharp
// Cmp.Modules.Identity.PublicApi/IIdentityApi.cs
namespace Cmp.Modules.Identity.PublicApi;

/// <summary>Contrato público en memoria del módulo Identity (Doc 01, Sección 4.2).</summary>
public interface IIdentityApi
{
    Task<IdentitySummaryDto?> GetByIdAsync(Guid userId, CancellationToken ct = default);
    Task<MembershipStatusDto> GetMembershipStatusAsync(Guid userId, Guid companyId, CancellationToken ct = default);
    Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct = default);
    Task<bool> EmailExistsAsync(byte[] emailHash, CancellationToken ct = default);
}

public sealed record MembershipDto(Guid MembershipId, Guid CompanyId, string Status);
```

### 5.4. Integration Events

| Evento | Disparador | Consumidores / mecanismo |
|---|---|---|
| `UserDeactivated` | Desactivación de `GlobalUser` | Revocación de sesiones, Push Revocation a productos, auditoría |
| `MembershipSuspended` | Suspensión de membresía | Revocación de tokens contextuales de esa empresa, Push Revocation |
| `SessionRevoked` | Logout, robo de token, desactivación, revocación administrativa | **Push Revocation** (webhook de alta prioridad, Sección 11.8) + auditoría |

Todos se persisten en el Transactional Outbox dentro de la transacción del comando (Sección 11.5).

---

## 6. Endpoints REST y matriz de pruebas

### 6.1. Endpoints

Los endpoints se exponen mediante `MapIdentityEndpoints`, `MapInvitationEndpoints` y `MapSessionEndpoints` (`this IEndpointRouteBuilder`) en `Cmp.Modules.Identity.Infrastructure` (Doc 01, Sección 4.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `POST` | `/api/v1/auth/login` | Público | `200` sesión + membresías | `401` credenciales inválidas, `423` cuenta bloqueada |
| `POST` | `/api/v1/auth/select-context` | Usuario autenticado (sesión base) | `200` access token contextual | `403` membresía/empresa no activa, `403 mfa_required` |
| `POST` | `/api/v1/auth/mfa/verify` | Usuario en desafío MFA | `200` tokens | `401` código inválido, `429` límite de intentos |
| `POST` | `/api/v1/auth/mfa/enroll` | Usuario con `mfa_enrollment_token` | `201` factor enrolado | `400`, `401` |
| `POST` | `/api/v1/auth/switch-context` | Usuario con sesión global activa | `200` nuevo access token contextual | `403` membresía/empresa no activa o step-up requerido |
| `POST` | `/api/v1/auth/refresh` | Cliente con refresh token válido | `200` nuevos tokens | `401` (incluye detección de reuso → revoca sesión) |
| `POST` | `/api/v1/auth/logout` | Usuario autenticado | `204` | `401` |
| `POST` | `/api/v1/auth/password-recovery` | Público | `202` (respuesta neutra, no revela existencia) | — |
| `POST` | `/api/v1/auth/password-reset` | Portador del token de recuperación | `204` | `400` token inválido/expirado |
| `POST` | `/api/v1/invitations` | Company Administrator | `201` | `400`, `403`, `409` (invitación pendiente duplicada) |
| `POST` | `/api/v1/invitations/{id}/accept` | Público con token de invitación | `200`/`201` | `410` expirada/cancelada |
| `DELETE` | `/api/v1/invitations/{id}` | Company Administrator | `204` | `404` |
| `GET` | `/api/v1/sessions` | Usuario autenticado | `200` lista de sesiones activas | `401` |
| `DELETE` | `/api/v1/sessions/{id}` | Usuario autenticado (propias) | `204` | `403`, `404` |
| `POST` | `/api/v1/auth/break-glass` | Solo cuenta break-glass (flujo aislado) | `200` + alerta crítica | `401` |

Notas:

- Todos los endpoints de sesión/invitación se auditan (Sección 14).
- `429` aplica a límites de intentos de login y códigos MFA (Sección 6.4).
- El endpoint break-glass no se lista en el portal y su descubrimiento está restringido.

### 6.2. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | `Register` con email válido | `GlobalUser` Active, `email_hash` HMAC correcto, clave individual creada |
| U2 | Email duplicado (mismo `email_hash`) | Rechazo por unicidad global (`ux_users_email_hash`) |
| U3 | Argon2id: misma contraseña, salts distintos | Hashes distintos (salt por usuario) |
| U4 | Verificación de contraseña correcta/incorrecta | `true` / `false` sin revelar causa |
| U5 | `EmailCode` con 6 intentos fallidos | Bloqueo temporal + auditoría |
| U6 | Nuevo código MFA invalida el anterior | El código previo no verifica |
| U7 | Invitación para `GlobalUser` existente | Crea `CompanyMembership` sin pedir contraseña |
| U8 | Segunda invitación `Pending` mismo email/empresa | Violación de `ux_invitations_pending` |
| U9 | Rotación: RT-1 usado dos veces | Revocación de toda la sesión + `SessionRevoked` |
| U10 | `switch-context` a empresa `Suspended` | `403` |
| U11 | Access Token con `amr` insuficiente para contexto exigente | Step-up exigido antes de emitir token |
| U12 | Crypto-Shredding: destrucción de clave individual | PII indescifrable; `audit_entries` intacto y cadena válida |

**Pruebas de integración (Testcontainers, PostgreSQL real):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Login correcto + selección de contexto | Access Token (10 min) con claims `sub`, `company_id`, `membership_id`, `role`, `amr` |
| I2 | CMP Admin intenta MFA por email | Rechazado: solo TOTP/WebAuthn (Sección 6.4) |
| I3 | Contexto exige MFA sin factor enrolado | Token restringido `mfa_enrollment`; sin Access Token contextual |
| I4 | `switch-context` con membresía Active y empresa Active | Nuevo token contextual sin reingresar contraseña |
| I5 | `switch-context` a empresa `Suspended` | `403` |
| I6 | Step-up MFA requerido no satisfecho | `403 {mfa_step_up_required}` |
| I7 | Reuso de refresh token rotado | Toda la sesión revocada + Push Revocation emitido |
| I8 | Recuperación de contraseña | Todas las sesiones activas invalidadas |
| I9 | Desactivación de usuario | Sesiones revocadas + `UserDeactivated` en Outbox |
| I10 | Validación de JWT por producto vía JWKS | Firma válida con `kid` actual; tras rotación, valida ambas claves |
| I11 | Token firmado con clave retirada del JWKS | Rechazado (401) |
| I12 | Break-glass: uso dispara alerta crítica y exige rotación | Alerta emitida; reuso sin rotación falla |
| I13 | Crypto-Shredding: destrucción de clave individual | PII indescifrable; `cmp_audit` sin cambios y cadena válida |
| I14 | Invitación de usuario existente crea solo `CompanyMembership` | Sin nuevo `GlobalUser`, sin nueva contraseña |
| I15 | `EmailCode` con expiración vencida | Rechazado; código anterior invalidado al regenerar |

**Criterios de aceptación generales:**

- Las pruebas de robo de token (U9, I7) y de aislamiento de contexto son bloqueantes en CI/CD (Sección 22.3).
- Ningún **log, evento de integración, token JWT ni registro de auditoría** expone PII en claro. El descifrado de PII ocurre **únicamente en memoria**, dentro de endpoints autorizados de perfil/miembros (con permiso específico y auditoría); nunca en telemetría, contratos de eventos ni tokens.
- Toda operación de revocación genera auditoría y Push Revocation cuando corresponde.

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 6.2 Identidad global + membresías; inscripción vs. exigencia MFA | Secciones 2.1, 3.1 |
| 6.3 Sesión base global, Access Tokens contextuales, intercambio de contexto | Secciones 3.2, 4.1 |
| 6.4 MFA por método (TOTP/WebAuthn para CMP Admin; email configurable) | Secciones 2.3, 3.1 |
| 6.5 Recuperación autónoma + asistencia excepcional | Sección 5.2 |
| 6.6 Sesiones múltiples, revocación | Sección 4.3 |
| 6.7 Cuentas administrativas y break-glass | Sección 4.5 |
| 7.1 Invitaciones con identidad global | Sección 5.1 |
| 11.7 Access tokens 5–15 min | Sección 4.1 |
| 11.8 Push Revocation | Secciones 3.3, 5.4 |
| 14 Sin PII en auditoría; Crypto-Shredding | Sección 2.2 |
| 16.2 Derecho al olvido sin romper auditoría | Sección 2.2 (borrado criptográfico) |
| 25.2 Parámetros de hashing y duración de tokens | Secciones 2.3, 4.1 |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 5 de la Sección 26 (Authorization).

---

**Fin de la Especificación de Arquitectura N.º 04 — CMP v0.2.1**
