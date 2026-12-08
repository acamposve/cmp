# CMP — Frontend Administrativo

**Especificación de Arquitectura N.º 16**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–15 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 16 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Arquitectura de la aplicación SPA y estructura modular (`src/frontend`)
3. Gestión segura de sesión, tokens, MFA y cambio de contexto en el navegador (Secciones 6.2, 6.3, 6.6 y 17.4)
4. Configuración regional estricta, visualizador PDF integrado y restricciones de UI (Secciones 13.3, 15.2 y 23)
5. Autorización en UI (renderizado condicional) y matriz de pruebas
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo del **Frontend Administrativo** (`src/frontend`, React + TypeScript), conforme a las Secciones 3.2, 6.2, 6.3, 13.3, 15.2, 17.4 y 23 de la constitución v0.2.1 y a los Documentos 01–15 (Aprobados). Cubre:

- La arquitectura de la SPA, el stack técnico y la estructura modular de `src/frontend` (Sección 3.2).
- La separación visual y de navegación entre el **Portal de Plataforma** (CMP Admin) y el **Portal de Empresa** (Company Administrator y usuarios).
- La gestión segura de sesión, tokens, MFA y cambio de contexto en el navegador (Secciones 6.2, 6.3, 6.6 y 17.4).
- La configuración regional estricta (español, `DD/MM/YYYY`, `1.234,56`, Zona Horaria Comercial Oficial), el visualizador PDF integrado y las restricciones de UI (Secciones 13.3, 15.2 y 23).
- La autorización en UI (renderizado condicional) y la matriz de pruebas frontend.

Este documento **no** define: los contratos de API (Doc 09, Aprobado), la estrategia de pruebas y despliegue completa (Punto 17 de la Sección 26, Documento 17) ni la infraestructura de despliegue (Doc 15, Aprobado).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Frontend React + TypeScript; desplegado independientemente; sin estado compartido en memoria entre procesos | 3.2, 3.3 |
| R2 | Identidad global única con membresías por empresa; selección de contexto (CompanyId) al iniciar sesión o emitir token; intercambio de contexto sin reingresar credenciales salvo MFA superior exigido | 6.2, 6.3 |
| R3 | Sesión base y Refresh Token del Principal Global; Access Tokens contextuales (5–15 min); múltiples sesiones simultáneas; consulta y cierre de sesiones | 6.3, 6.6 |
| R4 | MFA configurable por empresa y rol; obligatorio para CMP Admin (TOTP o WebAuthn/Passkeys, jamás código por correo); step-up al cambiar a contexto con MFA superior | 6.2, 6.4 |
| R5 | Visualizador PDF integrado: consultar, navegar páginas, zoom, descargar originales; consultas y descargas auditadas | 13.3 |
| R6 | Dashboard sin importes, ingresos, saldos ni métricas financieras | 15.2 |
| R7 | Protección de API: rate limiting, WAF, detección de anomalías; sin datos Restringidos en el navegador más allá de lo estrictamente necesario | 17.4, 17.1 |
| R8 | Interfaz exclusivamente en español; sin i18n inicial | 23.1 |
| R9 | Fechas `DD/MM/YYYY`; números `1.234,56`; UTC en backend; Zona Horaria Comercial Oficial de plataforma; sin zona horaria por empresa/usuario | 23.3, 23.4, 23.5 |
| R10 | El backend nunca confía en un CompanyId enviado libremente por el frontend | 4.2 |

---

## 2. Arquitectura de la aplicación SPA y estructura modular (`src/frontend`)

### 2.1. Stack técnico (Sección 3.2)

| Componente | Tecnología | Reglas |
|---|---|---|
| Framework | **React + TypeScript estricto** (`strict: true`, sin `any` implícito) | Sección 3.2 |
| Cliente HTTP | **Generado automáticamente** desde `contracts/openapi/v1/cmp-api.v1.yaml` (openapi-typescript + cliente tipado) | **Nunca escrito a mano** (Doc 01, Sección 6.1): el contrato OpenAPI es la única fuente de verdad; regeneración en CI ante cambios del contrato |
| Estado de servidor | **TanStack Query** (o equivalente) | Caché, reintentos, invalidación por clave; el estado de servidor jamás se duplica en stores locales |
| Estado de sesión | Contexto React (`SessionContext`) en memoria | Access Token contextual **solo en memoria** (Sección 3.1) |
| Enrutamiento | React Router con guardas de ruta por **contexto y permisos** | Rutas protegidas por portal, rol y permisos efectivos (Sección 5.1) |
| Estilos | Design system propio (tokens CSS) | Sin dependencias de UI pesadas; accesibilidad WCAG AA |
| Build | Vite; despliegue independiente (Sección 3.3: "frontend desplegado independientemente") | Assets estáticos tras CDN con CSP estricta (Doc 14, Sección 3.1) |

Reglas del stack:

1. **Cliente HTTP generado, jamás escrito a mano** (Doc 01, Sección 6.1): cualquier cambio de contrato se propaga regenerando el cliente; el CI falla si el cliente generado está desactualizado respecto a `cmp-api.v1.yaml`.
2. **TypeScript estricto:** los tipos del cliente OpenAPI alimentan directamente los componentes; sin `any`, sin casts inseguros.
3. **El frontend jamás envía CompanyId "libre":** el contexto viaja en el Access Token contextual (Doc 04); el backend lo determina del token, nunca del payload (Sección 4.2: "nunca confiará en un CompanyId enviado libremente por el frontend").

### 2.2. Estructura de carpetas de `src/frontend`

```text
src/frontend/
├── app/                    # bootstrap, rutas raíz, providers
├── app-platform/           # Portal de Plataforma (CMP Admin / Privacy Admin)
├── app-company/            # Portal de Empresa (Company Admin / usuarios)
├── shared/
│   ├── api/                # cliente HTTP generado (OpenAPI) + interceptores
│   ├── auth/               # SessionContext, token store en memoria, MFA, switch-context
│   ├── i18n-es/            # textos en español (sin motor i18n, Sección 23.1)
│   ├── formatting/         # fechas DD/MM/YYYY, números 1.234,56, UTC→ZHC (Sección 3.2)
│   ├── permissions/        # hooks de permisos efectivos (Sección 5.1)
│   └── components/         # design system, PdfViewer, DataTable, etc.
└── e2e/                    # pruebas Playwright (Sección 5.3)
```

Reglas de estructura:

1. **Dos portales, una SPA:** `app-platform` y `app-company` comparten `shared/` (cliente HTTP, sesión, formateo, componentes) pero tienen árboles de navegación y layouts separados; el portal se elige según los roles del contexto activo.
2. **Límites modulares espejo del backend** (Doc 01, Sección 4.1): cada carpeta de portal agrupa vistas por módulo (companies, billing, audit, privacy…); ninguna vista importa de otro módulo directamente, solo de `shared/`.
3. **Sin lógica de negocio en el cliente:** la UI consume contratos; toda regla de negocio reside en el backend (Sección 3.2: "los módulos de dominio y aplicación independientes de los mecanismos de infraestructura").

### 2.3. Los dos portales de la SPA

| Aspecto | **Portal de Plataforma** | **Portal de Empresa** |
|---|---|---|
| Roles | `CMP Admin Full`, `CMP Admin Operational`, `Privacy Administrator` | `Company Administrator` y usuarios finales |
| Alcance | Global (todas las empresas) | Su empresa (RLS, Doc 01, Sección 5.4) |
| Empresas | Gestión global (alta, suspensión, reactivación) | Perfil de su empresa (solo lectura salvo datos permitidos) |
| Productos y módulos | Catálogo, aprobación de capacidades (Doc 06, Sección 4.3.1) | Solicitud de módulos adicionales |
| Facturación | Registro de facturas externas y comprobantes PDF (Doc 08) | Visualización/descarga de facturas de su empresa (Doc 12) |
| Suscripciones y licencias | Gestión global | Visualización de sus licencias (Doc 07) |
| Integraciones | Credenciales M2M, webhooks, Dead Letter (Doc 09/10) | — |
| Auditoría | Consulta global (Doc 11) | — |
| Incidentes | Gestión de incidentes (Doc 14) | — |
| Privacidad | Solicitudes globales, Crypto-Shredding (Doc 13) | Autoservicio: consentimientos, solicitudes propias, sesiones |
| Dashboard | Dashboard operativo (Doc 15, Sección 5.2) | Resumen de su empresa |

Reglas de los portales:

1. **Separación visual y de navegación:** el usuario ve el portal que corresponde a los roles de su contexto activo; un `Company Administrator` jamás ve rutas del Portal de Plataforma y viceversa (guardas de ruta por rol, Sección 5.1).
2. **Un usuario puede ser admin de empresa y de plataforma:** el portal se elige por el contexto activo; el cambio de portal implica cambio de contexto (Sección 3.2).
3. **Privacy Administrator** accede solo a las vistas de privacidad del Portal de Plataforma (Doc 13, Sección 3.1: sin acceso administrativo global).
4. **Autoservicio de privacidad y sesiones** (Secciones 16.1 y 6.6): disponible para todos los usuarios en su perfil (consentimientos, solicitudes propias, sesiones activas con cierre individual o masivo).

---

## 3. Gestión segura de sesión, tokens, MFA y cambio de contexto en el navegador (Secciones 6.2, 6.3, 6.6 y 17.4)

### 3.1. Almacenamiento seguro de tokens (Secciones 6.3 y 17.4)

**Prohibición absoluta de guardar Access Tokens o Refresh Tokens en `localStorage` o `sessionStorage`** (protección contra XSS, Sección 17.4):

| Token | Almacenamiento | Justificación |
|---|---|---|
| **Access Token contextual** (5–15 min, CompanyId + Role) | **Exclusivamente en memoria** de la aplicación (variable del `SessionContext`, jamás en Web Storage ni cookies accesibles por JS) | Un XSS no puede extraerlo; al recargar la página se renueva silenciosamente con el Refresh Token |
| **Refresh Token global** (del Principal de Identidad Global) | Cookie **`HttpOnly; Secure; SameSite=Strict`**, scope del endpoint de renovación | Inaccesible para JavaScript (inmune a XSS); enviado solo a `/api/v1/auth/*` |
| Datos de sesión no sensibles (CompanyId, roles, permisos efectivos) | Memoria + `sessionStorage` (sin tokens) | Solo metadatos no sensibles; se rehidratan desde `/api/v1/auth/me` |

Reglas de almacenamiento:

1. **Prohibición absoluta de Web Storage para tokens** (Sección 17.4): verificado por pruebas E2E y revisión de código; ningún `localStorage.setItem`/`sessionStorage.setItem` con tokens (Sección 3.4, E2E-8).
2. **El Access Token vive solo en memoria** (Sección 6.3: "Access Tokens (5 a 15 minutos) serán contextuales"): al refrescar la página, el interceptor renueva silenciosamente con la cookie antes de la primera petición.
3. **Renovación silenciosa:** el interceptor renueva el Access Token con la cookie HttpOnly al recibir `401` (un solo intento concurrente, cola de peticiones); si la renovación falla, se cierra la sesión y se redirige al login.
4. **Defensa en profundidad CSRF para la cookie de Refresh Token:** además de `HttpOnly; Secure; SameSite=Strict`, las peticiones hacia `/api/v1/auth/refresh`, `/api/v1/auth/switch-context` y `/api/v1/auth/logout` exigen:
   - **Cabecera personalizada** (`X-Correlation-Id` / `X-Requested-With`): un formulario HTML cross-site no puede añadirla sin CORS previo; el backend rechaza con `403` las peticiones que no la incluyan.
   - **Validación estricta de `Origin` en el backend:** el origen de la petición debe coincidir con el origen autorizado de la SPA; peticiones con `Origin` ausente o no autorizado → `403 csrf_origin_rejected`, auditado (Doc 11).
5. **Sin datos Restringidos en el navegador** (Sección 17.1): los secretos M2M, claves y peppers jamás llegan al frontend; el único material sensible en el navegador es el token contextual efímero en memoria.

### 3.2. Flujo UI de login, enrolamiento/desafío MFA y selector de contexto

```mermaid
sequenceDiagram
    autonumber
    actor U as Usuario
    participant UI as SPA (src/frontend)
    participant API as CMP API (Identity, Doc 04)

    U->>UI: Login (email + contraseña)
    UI->>API: POST /api/v1/auth/login
    API-->>UI: 200 sesión base + membresías activas
    alt MFA exigido por política (Sección 6.4)
        UI->>API: POST /api/v1/auth/mfa/challenge
        U->>UI: Ingresa TOTP / Passkey / código por correo (según rol)
        UI->>API: POST /api/v1/auth/mfa/verify
        API-->>UI: 200 desafío satisfecho
    end
    alt Usuario con múltiples membresías
        UI-->>U: Pantalla de selección de empresa (CompanyId)
        U->>UI: Selecciona empresa
    end
    UI->>API: POST /api/v1/auth/token (contexto: CompanyId)
    API-->>UI: 200 Access Token contextual (CompanyId + roles)
    UI->>UI: Portal según roles del contexto
    Note over UI,API: Cambio posterior de empresa (misma sesión):<br/>POST /api/v1/auth/switch-context (Sección 6.3)
```

Reglas del flujo de login:

1. **Selección de empresa al iniciar sesión** (Sección 6.2): si el usuario posee múltiples membresías, la pantalla de selección de empresa (`CompanyId`) se muestra tras el login (y tras el desafío MFA si aplica); con una sola membresía, el contexto se emite directamente.
2. **Enrolamiento MFA antes del token** (Sección 6.2: "si un contexto exige MFA y el usuario no tiene un factor compatible enrolado, el sistema le exigirá configurarlo antes de emitir el token de contexto"): la UI guía el enrolamiento (TOTP, WebAuthn/Passkeys; código por correo solo si la empresa lo habilita para el rol; **jamás para CMP Admin**, Sección 6.4).
3. **MFA obligatorio para CMP Admin** (Sección 6.4): TOTP o WebAuthn/Passkeys; el flujo de login del Portal de Plataforma exige MFA siempre.
4. **Múltiples sesiones simultáneas** (Sección 6.6): el usuario consulta sus sesiones activas, cierra una o cierra las demás (autoservicio en su perfil).

### 3.3. Cambio de contexto (switch-context) y step-up MFA

El cambio entre empresas activas dentro de una misma sesión se realiza mediante **intercambio explícito de contexto** (Sección 6.3: "intercambio explícito de contexto"), sin reingresar credenciales:

| Elemento de UI | Comportamiento |
|---|---|
| **Pantalla de selección de empresa** | Tras el login, si hay múltiples membresías: lista de empresas activas con su rol; selección → `POST /api/v1/auth/switch-context` |
| **Barra superior con selector rápido** | Dropdown con las empresas de la sesión; cambio → `POST /api/v1/auth/switch-context` → nuevo Access Token contextual → recarga de datos del portal |
| **Step-up MFA transparente** | Si la empresa destino (o una operación crítica) exige un nivel de MFA superior aún no satisfecho (Sección 6.3: "salvo que la empresa destino exija un nivel de MFA superior aún no satisfecho en la sesión"), la UI muestra el desafío MFA antes de emitir el token; si el usuario no tiene el factor compatible, se le guía al enrolamiento (Sección 6.2) |
| **Operaciones críticas con step-up** | `anular factura Paid` (Doc 08), `eliminación física de documento` (Doc 12, Sección 4.3), ejecución de Crypto-Shredding (Doc 13, Sección 4.1): la UI solicita re-autenticación (step-up) antes de invocar el endpoint; el backend valida el step-up (Doc 04) |

Reglas del cambio de contexto:

1. **Sin reingreso de credenciales salvo MFA superior** (Sección 6.3): el intercambio valida que la membresía y la empresa sigan activas; si el contexto destino exige MFA superior no satisfecho, se exige step-up antes de emitir el nuevo token.
2. **El selector de contexto jamás envía CompanyId "libre":** `switch-context` valida la membresía en el backend y emite un nuevo Access Token contextual; el CompanyId viaja en el token (Sección 4.2).
3. **El cambio de contexto limpia el estado de servidor** (caché de TanStack Query) para evitar fugas de datos entre empresas; la invalidación es total al cambiar de contexto.
4. **Auditoría:** cada cambio de contexto y cada step-up quedan auditados en el backend (Doc 11); la UI muestra el contexto activo (empresa + rol) siempre visible en la barra superior.

### 3.4. Propagación de `X-Correlation-Id` y errores RFC 9457

| Aspecto | Implementación |
|---|---|
| **Correlación** | El interceptor del cliente HTTP genera/propaga `X-Correlation-Id` (UUID v7) en **cada petición** y lo propaga en la traza (W3C `traceparent`, Doc 15, Sección 4.1) |
| **Errores RFC 9457** | El backend responde `application/problem+json` (Doc 09, Sección 2.4); la UI muestra un mensaje amigable en español con el `correlationId` visible para soporte técnico, **sin exponer detalles internos** (stack, SQL, infraestructura) |
| **Manejo por código** | `401` → renovación silenciosa o login; `403` → mensaje de permisos; `429` → mensaje con `Retry-After`; `429`/`5xx` → reintento con backoff (TanStack Query) |

Reglas de correlación y errores:

1. **`X-Correlation-Id` en cada petición** (Doc 09, Sección 6.3): generado en el frontend si no existe, propagado por el backend a auditoría, Outbox y webhooks (Doc 15, Sección 4.1); el usuario puede reportarlo y soporte reconstruye la traza completa.
2. **Errores RFC 9457 amigables:** el componente de error muestra título, detalle seguro y el `correlationId` copiable; jamás stack traces, SQL ni secretos (Sección 17.1).
3. **`429 Too Many Requests`** (Doc 14, Sección 3.2): la UI muestra "Demasiadas solicitudes. Reintente en N segundos" con `Retry-After`, sin reintentos automáticos agresivos.

---

## 4. Configuración regional estricta, visualizador PDF integrado y restricciones de UI (Secciones 13.3, 15.2 y 23)

### 4.1. Idioma español exclusivo (Sección 23.1)

- **Interfaz exclusivamente en español** (Sección 23.1: "interfaz exclusivamente en español"): todos los textos, etiquetas, mensajes de validación, errores y estados vacíos están en español.
- **Sin motor i18n multi-idioma inicial** (Sección 23.1: "no se implementará internacionalización inicialmente"): los textos viven en `shared/i18n-es/` como módulos TypeScript tipados (sin librería i18n); la estructura permite una futura internacionalización sin reescritura, pero no se implementa.
- **Los datos admiten todos los idiomas y caracteres Unicode** (Sección 23.2): la UI renderiza cualquier contenido Unicode (UTF-8) sin normalizar ni restringir datos de usuarios.

### 4.2. Formateo regional obligatorio (Secciones 23.3, 23.4 y 23.5)

| Aspecto | Regla | Implementación |
|---|---|---|
| **Fechas** | **`DD/MM/YYYY`** (y `DD/MM/YYYY HH:mm` cuando aplique) | Formateador central `formatDate`/`formatDateTime` en `shared/formatting` |
| **Conversión de zona horaria** | Los timestamps UTC de la API se convierten a la **Zona Horaria Comercial Oficial** de la plataforma (Sección 23.5) | Conversión en el cliente con la zona configurada por la plataforma (inyectada en el bootstrap); **sin selector de zona horaria por usuario o empresa** (Sección 23.5: "no habrá configuración de zona horaria por empresa ni usuario") |
| **Números** | **`1.234,56`** (punto = miles, coma = decimal) | Formateador central `formatNumber` (Sección 23.4); usado por contadores, porcentajes y cualquier cifra |
| **Backend UTC estricto** | La API emite y recibe `timestamptz` UTC (Sección 23.5); la conversión a ZHC es **solo de presentación** | Jamás se envía una fecha local al backend; los inputs de fecha se convierten a UTC antes de enviar |

Reglas de formateo:

1. **Fechas `DD/MM/YYYY`** (Sección 23.3): todo timestamp se muestra en `DD/MM/YYYY` (o `DD/MM/YYYY HH:mm` cuando aplique), convertido de UTC a la Zona Horaria Comercial Oficial (Sección 23.5: "el frontend convertirá y presentará los timestamps en la zona horaria correspondiente").
2. **Números `1.234,56`** (Sección 23.4): punto como separador de miles, coma como decimal; un único formateador central, sin formateo ad-hoc en componentes.
3. **Zona Horaria Comercial Oficial única** (Sección 23.5): configurable a nivel de plataforma; **sin selector de zona horaria por usuario o empresa** (Sección 23.5); la UI la obtiene de la configuración de plataforma y la aplica globalmente.
4. **Los cortes administrativos se muestran en ZHC** (Sección 23.5): vencimientos, períodos de gracia, renovaciones y mora se presentan convertidos; el backend sigue operando en UTC estricto.

### 4.3. Visualizador PDF integrado (Sección 13.3)

Componente aislado (`shared/components/PdfViewer`) que consume el proxy autenticado de Documents (Doc 12, Sección 4.1):

| Capacidad | Implementación |
|---|---|
| **Consultar documentos** | `GET /api/v1/documents/{id}/content` en **streaming** (rango de bytes, sin descarga completa previa) |
| **Navegar páginas** | Controles de navegación de páginas (anterior/siguiente, salto a página) |
| **Zoom** | Ajuste de escala (ajustar a página, 50 %–400 %) |
| **Descargar originales** | `GET /api/v1/documents/{id}/download` (descarga del original con verificación SHA-256 en el backend, Doc 12, Sección 4.1) |
| **CSP estricta** | El visualizador corre en un contexto aislado (iframe sandbox / worker) con CSP propia: `default-src 'self'`; sin scripts inline; sin orígenes externos (Doc 14, Sección 3.1) |

Reglas del visualizador:

1. **Solo por el proxy autenticado** (Doc 12, Sección 4.1): el visualizador jamás recibe URLs del bucket ni URLs pre-firmadas de larga vida; el contenido fluye por el proxy autenticado con RLS y verificación SHA-256.
2. **Consultas y descargas auditadas** (Sección 13.3: "las consultas y descargas relevantes quedarán registradas en auditoría"): cada `content`/`download` genera registro en `cmp_audit` (Doc 12, Sección 4.1); la UI no necesita hacer nada especial.
3. **CSP estricta** (Doc 14, Sección 3.1): el visualizador corre bajo la CSP restrictiva de la aplicación (`default-src 'self'`, sin inline scripts); el PDF se renderiza con un visor de código propio (pdf.js) sin plugins externos.
4. **Sin caché persistente del contenido:** `Cache-Control: private, no-store` en las respuestas de contenido; el visor no persiste PDFs en disco del navegador más allá de la sesión de visualización.

### 4.4. Prohibición de métricas monetarias en Dashboard y Facturas (Secciones 2.2 y 15.2)

**Confirmación explícita: ningún componente UI renderiza importes, monedas, impuestos ni gráficos financieros** (Secciones 2.2 y 15.2):

1. **Dashboard sin importes** (Sección 15.2): las vistas del dashboard (`IAdministrationApi`, Doc 15, Sección 6.1) exponen **contadores enteros**; la UI jamás renderiza importes, monedas, impuestos ni gráficos financieros; verificado por pruebas de arquitectura (Sección 5.3, U5) y revisión de código.
2. **Facturas sin importes** (Sección 2.2): CMP no gestiona importes ni montos monetarios; la UI muestra facturas como registros (número, fecha, estado, comprobante PDF), jamás como valores monetarios.
3. **Sin gráficos financieros:** ninguna librería de gráficos recibe datos monetarios; los gráficos del dashboard son de contadores (empresas, facturas por estado, eventos).
4. **El formateador de números `1.234,56`** (Sección 23.4) se usa para contadores, porcentajes y tamaños (bytes), **jamás para importes monetarios** (que no existen en CMP).

---

## 5. Autorización en UI (renderizado condicional) y matriz de pruebas

### 5.1. Autorización en UI con permisos efectivos

La UI consume los **permisos efectivos** del contexto activo (`GET /api/v1/memberships/{id}/effective-permissions`, Doc 05) para **ocultar o deshabilitar** acciones no permitidas:

```typescript
// shared/permissions/usePermissions.ts (esquema conceptual)
export function usePermissions(): PermissionChecker {
  const { effectivePermissions } = useSessionContext();
  // effectivePermissions: cargado al emitir el token y al cambiar de contexto,
  // desde GET /api/v1/memberships/{id}/effective-permissions (Doc 05)
  return {
    can: (permission: string) => effectivePermissions.includes(permission),
    // Ejemplos: "billing.invoices.void", "documents.physical-delete",
    //           "privacy.requests.approve-erasure", "integrations.credentials.rotate"
  };
}
```

Reglas de autorización en UI:

1. **Renderizado condicional, no seguridad:** la UI oculta o deshabilita acciones no permitidas para una experiencia limpia, pero **la seguridad real reside en el backend y RLS** (Doc 01, Sección 5.4; Sección 4.2): ocultar un botón jamás es un control de seguridad; el backend rechaza con `403` cualquier llamada no autorizada.
2. **Permisos efectivos, no roles crudos** (Doc 05): la UI evalúa permisos efectivos (roles personalizados + roles del sistema, Doc 05), no nombres de rol hardcodeados; los hooks se alimentan de `effective-permissions`.
3. **Guardas de ruta por portal y permiso** (Sección 2.3): las rutas del Portal de Plataforma exigen roles de plataforma; las del Portal de Empresa, membresía activa; el acceso no autorizado redirige a una pantalla "Sin permisos" (sin revelar existencia de recursos).
4. **Acciones críticas con step-up:** los botones de operaciones críticas (anular factura Paid, eliminación física de documento, Crypto-Shredding) disparan el flujo de step-up MFA (Sección 3.3) antes de invocar el endpoint.
5. **El backend es la única fuente de verdad:** si el backend responde `403`, la UI muestra el mensaje de permisos y actualiza los permisos efectivos (posible desincronización tras cambio de roles).

### 5.2. Matriz de pruebas unitarias (componentes y formateadores)

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | `formatDate` | `2026-03-07T14:30:00Z` → `07/03/2026` en ZHC (Sección 23.3) |
| U2 | `formatDateTime` | `2026-03-07T14:30:00Z` → `DD/MM/YYYY HH:mm` en ZHC (Sección 23.3) |
| U3 | Conversión UTC → ZHC | Timestamp UTC convertido a la Zona Horaria Comercial Oficial configurada (Sección 23.5) |
| U4 | Sin selector de zona horaria | Ningún componente expone selector de zona horaria (Sección 23.5) |
| U5 | `formatNumber` | `1234.56` → `1.234,56`; `1234567` → `1.234.567` (Sección 23.4) |
| U6 | Textos en español | Ningún texto hardcodeado en otro idioma; catálogo `i18n-es` completo (Sección 23.1) |
| U7 | Cliente HTTP generado | El cliente regenerado compila sin cambios manuales; tipos alineados con `cmp-api.v1.yaml` (Doc 01, Sección 6.1) |
| U8 | Token solo en memoria | El `SessionContext` jamás persiste tokens en Web Storage (prueba de arquitectura) |
| U9 | Dashboard sin importes | Ningún componente renderiza campos monetarios (prueba de arquitectura sobre DTOs, Sección 15.2) |
| U10 | Renderizado condicional por permiso | Sin permiso `billing.invoices.void` → acción oculta/deshabilitada; con permiso → visible |
| U11 | Guarda de ruta por portal | `Company Administrator` no accede a rutas de plataforma (redirección a su portal) |
| U12 | Limpieza de caché al cambiar contexto | `switch-context` invalida toda la caché de TanStack Query |

**Pruebas E2E (Playwright):**

| # | Escenario | Resultado esperado |
|---|---|---|
| E2E-1 | Login multi-empresa | Usuario con 2 membresías → pantalla de selección de empresa; selección → portal correcto |
| E2E-2 | Login con MFA obligatorio (CMP Admin) | Login de CMP Admin exige TOTP/Passkey; sin MFA no hay acceso al Portal de Plataforma |
| E2E-3 | Enrolamiento MFA guiado | Contexto con MFA exigido y sin factor enrolado → flujo de enrolamiento antes del token (Sección 6.2) |
| E2E-4 | Cambio de contexto (switch-context) | Selector superior → nuevo contexto sin reingresar credenciales; datos de la nueva empresa cargados; caché anterior limpia |
| E2E-5 | Step-up MFA en operación crítica | `anular factura Paid` → desafío MFA → operación ejecutada; cancelación → sin efecto |
| E2E-6 | Step-up por cambio de contexto con MFA superior | Cambio a empresa con MFA superior → desafío antes de emitir token (Sección 6.3) |
| E2E-7 | Visualizador PDF | Apertura de factura → navegación de páginas, zoom y descarga funcionan; consultas auditadas en backend |
| E2E-8 | Tokens fuera de Web Storage | Tras login completo, `localStorage`/`sessionStorage` sin Access/Refresh Tokens (solo metadatos no sensibles) |
| E2E-9 | Renovación silenciosa | Access Token expirado → renovación automática con cookie HttpOnly; sin interrupción al usuario |
| E2E-10 | Error RFC 9457 con correlationId | Error de backend → mensaje amigable en español con `correlationId` visible y copiable |
| E2E-11 | Aislamiento visual por rol | `Company Administrator` no ve rutas ni datos del Portal de Plataforma; intento de URL directa → pantalla de permisos |
| E2E-12 | Formateo regional en vistas | Fechas `DD/MM/YYYY` y números `1.234,56` en dashboard, facturas y auditoría |
| E2E-13 | Dashboard sin importes | Ningún elemento del dashboard muestra importes, monedas ni impuestos (Sección 15.2) |
| E2E-14 | Autoservicio de sesiones | Usuario consulta sesiones activas, cierra una y cierra las demás (Sección 6.6) |
| E2E-15 | Autoservicio de privacidad | Usuario consulta consentimientos y abre solicitud de acceso (Doc 13, Sección 3.1) |

**Criterios de aceptación generales:**

- Las pruebas de tokens fuera de Web Storage (E2E-8), aislamiento visual por rol (U11, E2E-11) y dashboard sin importes (U5) son **bloqueantes en CI/CD** (Sección 22.3).
- Ningún token en `localStorage`/`sessionStorage` (Sección 17.4); el Access Token vive solo en memoria y el Refresh Token solo en cookie `HttpOnly; Secure; SameSite=Strict`.
- Ningún componente renderiza importes, monedas, impuestos ni gráficos financieros (Secciones 2.2 y 15.2).
- Toda la interfaz está en español (Sección 23.1) con fechas `DD/MM/YYYY` y números `1.234,56` (Secciones 23.3 y 23.4), convertidos a la Zona Horaria Comercial Oficial (Sección 23.5).

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 3.2 React + TypeScript; OpenAPI como contrato; módulos independientes de infraestructura | Sección 2.1 |
| 3.3 Frontend desplegado independientemente | Sección 2.1 |
| 4.2 El backend nunca confía en CompanyId del frontend | Secciones 2.1, 3.3 |
| 6.2 Identidad global + membresías; selección de contexto; enrolamiento MFA antes del token | Secciones 2.3, 3.2 |
| 6.3 Access Tokens contextuales 5–15 min; Refresh Token del Principal Global; intercambio explícito de contexto; step-up por MFA superior | Secciones 3.1, 3.3 |
| 6.4 MFA configurable por empresa/rol; obligatorio TOTP/WebAuthn para CMP Admin; jamás correo para CMP Admin | Sección 3.2 |
| 6.6 Múltiples sesiones; consulta y cierre por el usuario | Secciones 3.2, 2.3 |
| 13.3 Visualizador PDF: consultar, navegar, zoom, descargar; auditado | Sección 4.3 |
| 15.2 Dashboard sin importes/ingresos/saldos | Sección 4.4 |
| 17.4 Protección XSS; sin tokens en Web Storage; rate limiting visible (429) | Secciones 3.1, 3.4 |
| 17.1 Sin datos Restringidos en el navegador | Sección 3.1 |
| 23.1 Español exclusivo; sin i18n inicial | Sección 4.1 |
| 23.2 Datos Unicode completos | Sección 4.1 |
| 23.3 Fechas DD/MM/YYYY | Sección 4.2 |
| 23.4 Números 1.234,56 | Sección 4.2 |
| 23.5 UTC en backend; Zona Horaria Comercial Oficial; sin zona por empresa/usuario | Sección 4.2 |
| 15.2 Dashboard sin importes/ingresos/saldos | Sección 4.4 |
| 13.3 Visualizador PDF integrado con auditoría | Sección 4.3 |
| 24.1 UUID v7 (`X-Correlation-Id`) | Sección 3.4 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 17 de la Sección 26 (Estrategia de pruebas y despliegue), desarrollado en el Documento 17, cierre de la fase de diseño.

---

**Fin de la Especificación de Arquitectura N.º 16 — CMP v0.2.1**


