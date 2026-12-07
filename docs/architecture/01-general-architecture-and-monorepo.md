# CMP — Arquitectura General y Estructura del Monorepo

**Especificación de Arquitectura N.º 01**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado - Línea base cerrada para diseño detallado)
**Estado:** Aprobado
**Alcance:** Punto 1 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Topología de alto nivel y fronteras del sistema
3. Estructura física del monorepo
4. Arquitectura interna del Modular Monolith
5. Persistencia multi-tenant y RLS en PostgreSQL
6. Contratos agnósticos y documentación en el monorepo
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento define la arquitectura general y la estructura física del monorepo de **Central Management Platform (CMP)**, conforme a la Especificación Maestra v0.2.1. Cubre:

- Topología de componentes y fronteras del sistema.
- Estructura física del monorepo y convenciones de nombres.
- Arquitectura interna del Modular Monolith (16 dominios de la Sección 3.4).
- Estrategia de persistencia multi-tenant con RLS en PostgreSQL.
- Ubicación y flujo de contratos agnósticos (OpenAPI, JSON Schema) y ADRs.

Este documento **no** define: modelo de datos detallado por módulo, contratos de API por endpoint, contratos de eventos por tipo, ni la estrategia de despliegue por proveedor. Cada uno de esos aspectos se especificará en los documentos de arquitectura 02–17 según el orden de la Sección 26 de la constitución.

### 1.1. Restricciones normativas vinculantes

Toda decisión de este documento está sujeta a la constitución v0.2.1. Las restricciones de mayor impacto arquitectónico son:

| # | Restricción | Sección |
|---|---|---|
| R1 | Modular Monolith con procesos independientes (Frontend, API, Worker) | 3.1 |
| R2 | Única base de datos PostgreSQL compartida, discriminación estricta por `CompanyId` + RLS obligatorio | 4.2 |
| R3 | Documentos en Object Storage compatible con S3 vía interfaz `DocumentStorage`; en PostgreSQL solo metadatos + SHA-256 | 3.2, 13.1 |
| R4 | Identidad global (`UserId`) + membresías por empresa (`CompanyMembership`); sesión base y Refresh Token globales, Access Tokens contextuales (5–15 min) | 6.2, 6.3, 11.7 |
| R5 | Transactional Outbox en PostgreSQL; Worker independiente; evolución futura a RabbitMQ sin cambiar contratos | 11.5 |
| R6 | Auditoría append-only con encadenamiento criptográfico de hashes y sin PII directa | 14 |
| R7 | Persistencia estricta en UTC (`timestamptz`); Zona Horaria Comercial Oficial configurable | 23.5 |
| R8 | Tres entornos (Development, Staging, Production) con validación en Staging antes de Producción | 20.1, 20.2 |
| R9 | Monorepo privado con límites modulares claros para permitir futura separación | 21.1 |
| R10 | Access tokens de 5–15 minutos; Signed License Leases de 72 h; Push Revocation y Sync Digest | 11.7, 11.8 |
| R11 | Notificaciones transaccionales críticas obligatorias a Company Administrators | 15.1 |
| R12 | Deny-overrides delimitado por el techo de capacidades del plan | 7.5 |

---

## 2. Topología de alto nivel y fronteras del sistema

### 2.1. Diagrama de componentes

```mermaid
flowchart TB
    subgraph Users["Usuarios"]
        CA["Company Administrator /<br/>Usuarios de empresa"]
        ADM["CMP Admin /<br/>Privacy Administrator"]
    end

    subgraph CMP["Sistema CMP (límite de confianza)"]
        FE["Frontend Administrativo<br/>React + TypeScript<br/>(SPA estática)"]
        API["CMP API<br/>.NET 10 Web API<br/>(stateless, N instancias)"]
        WK["CMP Worker<br/>.NET 10 Background Worker<br/>(stateless, N instancias)"]

        subgraph PG["PostgreSQL (HA)"]
            SCHEMAS["Esquemas por módulo<br/>RLS obligatorio<br/>Transactional Outbox<br/>Audit append-only"]
        end

        subgraph OBJ["Object Storage S3/MinIO"]
            BUCKETS["Buckets por entorno<br/>DocumentStorage"]
        end

        SM["Secret Manager<br/>(credenciales, claves JWT,<br/>HMAC, claves de cifrado)"]
        OTC["OpenTelemetry Collector<br/>(métricas, logs, trazas)"]
    end

    subgraph SAT["Productos Satélite (externos a CMP)"]
        P1["Producto A"]
        P2["Producto B"]
    end

    CA -->|"HTTPS"| FE
    ADM -->|"HTTPS"| FE
    FE -->|"REST /api/v1 (HTTPS, JWT contextual)"| API
    API -->|"SQL (TLS)"| PG
    WK -->|"SQL (TLS)"| PG
    API -->|"S3 API (TLS)"| OBJ
    WK -->|"S3 API (TLS)"| OBJ
    API -.->|"trazas/métricas/logs"| OTC
    WK -.->|"trazas/métricas/logs"| OTC
    API -.->|"secretos al arranque"| SM
    WK -.->|"secretos al arranque"| SM
    API <-->|"REST /api/v1 + Webhooks HMAC-SHA256"| SAT
    WK -->|"Outbox → Webhooks HMAC-SHA256"| SAT
    SAT -->|"REST /api/v1 (ClientId/ClientSecret + token de usuario)"| API
```

> Nota: las flechas punteadas hacia el Secret Manager y el OpenTelemetry Collector representan dependencias de infraestructura (arranque y telemetría), no flujo de negocio.

### 2.2. Fronteras del sistema

| Frontera | Atravesada por | Mecanismo de control |
|---|---|---|
| Navegador ↔ CMP | Frontend administrativo | HTTPS/TLS, JWT contextual, rate limiting, WAF |
| Producto satélite ↔ CMP | CMP API (`/api/v1`) | HTTPS, ClientId/ClientSecret M2M + token de usuario, HMAC en webhooks salientes |
| CMP ↔ Object Storage | Interfaz `DocumentStorage` | Credenciales de servicio con permisos mínimos, TLS |
| CMP ↔ Secret Manager | Arranque de API/Worker | Identidad de componente, auditoría de acceso a secretos |
| CMP ↔ OpenTelemetry Collector | Instrumentación OTel | Canal dedicado, sin datos restringidos en logs |

Fronteras internas: la única frontera de confianza interna es la **base de datos**. API y Worker comparten los mismos módulos de dominio y aplicación (Sección 3.3 de la constitución) y se diferencian únicamente por el host de ejecución y el perfil de capacidades habilitadas.

### 2.3. Comunicación síncrona vs. asíncrona

| Interacción | Tipo | Justificación |
|---|---|---|
| Frontend → API | Síncrona (REST) | Operaciones de consulta y comando con respuesta inmediata; el usuario espera el resultado. |
| Producto → API (validar token, consultar licencia, estado) | Síncrona (REST) | El producto necesita una respuesta autoritativa inmediata para decidir acceso. |
| Producto → API (solicitar módulo) | Síncrona (REST) | El producto necesita el identificador y estado inicial de la solicitud. |
| API → Worker (procesamiento diferido) | Asíncrona (Outbox) | Desacopla la transacción de negocio del trabajo pesado (distribución de eventos, notificaciones, cálculo de mora). |
| CMP → Producto (cambios de estado) | Asíncrona (Webhooks HMAC) | Notificación de cambios sin acoplar la disponibilidad de CMP a la del producto; reintentos y Dead Letter. |
| CMP → Producto (revocaciones críticas) | Asíncrona de alta prioridad (Push Revocation) | Minimizar latencia de revocación sin depender de expiración de tokens (Sección 11.8). |
| Producto → CMP (recuperación de drift) | Síncrona puntual (Sync Digest) | Comparación ligera de hash de estado; resincronización completa solo ante divergencia. |
| API/Worker → Secret Manager | Síncrona (solo arranque) | Los secretos se resuelven al inicio; no se consultan por request. |
| API/Worker → OTel Collector | Asíncrona (batch) | La telemetría nunca debe bloquear ni acoplar el camino crítico. |

Regla general: **síncrono solo cuando el emisor necesita la respuesta para continuar**; todo lo demás viaja por el Outbox con reintentos, confirmación de entrega, Dead Letter, idempotencia y reprocesamiento manual (Sección 11.5).

### 2.4. Ausencia de estado en memoria

Ningún componente mantiene estado de negocio en memoria:

- **API stateless:** cualquier instancia puede atender cualquier solicitud. La autorización se resuelve con el JWT contextual y la base de datos; no existen cachés de permisos en memoria compartidas entre instancias. Esto permite escalar horizontalmente la API sin afinidad de sesión ni sticky sessions.
- **Worker stateless:** el Worker es un consumidor idempotente del Outbox y de tareas programadas; su estado de avance vive en PostgreSQL (cursores, intentos, Dead Letter), por lo que puede replicarse y reiniciarse sin pérdida.
- **Consecuencia normativa:** cumple la Sección 3.3 de la constitución ("no se dependerá de estado compartido en memoria") y habilita el despliegue gradual y el rollback automático de la Sección 20.2 sin ventanas de inconsistencia.
- **Límite explícito:** se permiten cachés locales de solo lectura de datos de referencia inmutables (catálogo de productos/módulos) con TTL corto, nunca de estado comercial, licencias, permisos o identidad, que son autoritativos en PostgreSQL.

---

## 3. Estructura física del monorepo

### 3.1. Árbol de directorios

```text
cmp/
├── src/
│   ├── frontend/                              # Aplicación React + TypeScript
│   │   ├── src/
│   │   │   ├── app/                           # Bootstrap, routing, providers globales
│   │   │   ├── features/                      # Un folder por módulo de dominio (kebab-case)
│   │   │   │   ├── companies/
│   │   │   │   ├── identity/
│   │   │   │   ├── authorization/
│   │   │   │   ├── products/
│   │   │   │   ├── modules/
│   │   │   │   ├── subscriptions/
│   │   │   │   ├── billing-documents/
│   │   │   │   ├── licenses/
│   │   │   │   ├── integrations/
│   │   │   │   ├── events/
│   │   │   │   ├── audit/
│   │   │   │   ├── notifications/
│   │   │   │   ├── privacy/
│   │   │   │   ├── documents/
│   │   │   │   ├── security-incidents/
│   │   │   │   └── administration/
│   │   │   ├── shared/                        # Componentes, hooks y utilidades transversales
│   │   │   │   ├── components/
│   │   │   │   ├── api/                       # Cliente HTTP generado desde OpenAPI
│   │   │   │   ├── auth/                      # Gestión de sesión, contexto de empresa, MFA
│   │   │   │   └── i18n/                      # Textos en español (único idioma, Sección 23.1)
│   │   │   └── types/                         # Tipos compartidos generados desde contratos
│   │   ├── public/
│   │   ├── package.json
│   │   ├── tsconfig.json
│   │   ├── vite.config.ts
│   │   └── .eslintrc.cjs
│   │
│   ├── buildingblocks/                        # Paquetes compartidos sin lógica de negocio
│   │   ├── Cmp.BuildingBlocks.Domain/         # BaseEntity, ValueObject, DomainEvent, Result, errores
│   │   ├── Cmp.BuildingBlocks.Application/    # Behaviors de mediador, validación, abstracciones
│   │   ├── Cmp.BuildingBlocks.Infrastructure/ # Interceptor RLS, Outbox, UnitOfWork, OTel
│   │   ├── Cmp.BuildingBlocks.Contracts/      # Tipos base de contratos públicos entre módulos
│   │   └── Cmp.BuildingBlocks.EventContracts/ # Tipos base de Integration Events (JSON Schema)
│   │
│   ├── modules/                               # Un folder por dominio (Sección 3.4)
│   │   ├── Companies/
│   │   │   ├── Cmp.Modules.Companies.Domain/
│   │   │   ├── Cmp.Modules.Companies.Application/
│   │   │   ├── Cmp.Modules.Companies.Infrastructure/
│   │   │   └── Cmp.Modules.Companies.PublicApi/      # Contratos públicos en memoria
│   │   ├── Identity/
│   │   │   ├── Cmp.Modules.Identity.Domain/
│   │   │   ├── Cmp.Modules.Identity.Application/
│   │   │   ├── Cmp.Modules.Identity.Infrastructure/
│   │   │   └── Cmp.Modules.Identity.PublicApi/
│   │   ├── Authorization/
│   │   │   ├── Cmp.Modules.Authorization.Domain/
│   │   │   ├── Cmp.Modules.Authorization.Application/
│   │   │   ├── Cmp.Modules.Authorization.Infrastructure/
│   │   │   └── Cmp.Modules.Authorization.PublicApi/
│   │   ├── Products/
│   │   │   ├── Cmp.Modules.Products.Domain/
│   │   │   ├── Cmp.Modules.Products.Application/
│   │   │   ├── Cmp.Modules.Products.Infrastructure/
│   │   │   └── Cmp.Modules.Products.PublicApi/
│   │   ├── Modules/
│   │   │   ├── Cmp.Modules.Modules.Domain/
│   │   │   ├── Cmp.Modules.Modules.Application/
│   │   │   ├── Cmp.Modules.Modules.Infrastructure/
│   │   │   └── Cmp.Modules.Modules.PublicApi/
│   │   ├── Subscriptions/
│   │   │   ├── Cmp.Modules.Subscriptions.Domain/
│   │   │   ├── Cmp.Modules.Subscriptions.Application/
│   │   │   ├── Cmp.Modules.Subscriptions.Infrastructure/
│   │   │   └── Cmp.Modules.Subscriptions.PublicApi/
│   │   ├── BillingDocuments/
│   │   │   ├── Cmp.Modules.BillingDocuments.Domain/
│   │   │   ├── Cmp.Modules.BillingDocuments.Application/
│   │   │   ├── Cmp.Modules.BillingDocuments.Infrastructure/
│   │   │   └── Cmp.Modules.BillingDocuments.PublicApi/
│   │   ├── Licenses/
│   │   │   ├── Cmp.Modules.Licenses.Domain/
│   │   │   ├── Cmp.Modules.Licenses.Application/
│   │   │   ├── Cmp.Modules.Licenses.Infrastructure/
│   │   │   └── Cmp.Modules.Licenses.PublicApi/
│   │   ├── Integrations/
│   │   │   ├── Cmp.Modules.Integrations.Domain/
│   │   │   ├── Cmp.Modules.Integrations.Application/
│   │   │   ├── Cmp.Modules.Integrations.Infrastructure/
│   │   │   └── Cmp.Modules.Integrations.PublicApi/
│   │   ├── Events/
│   │   │   ├── Cmp.Modules.Events.Domain/
│   │   │   ├── Cmp.Modules.Events.Application/
│   │   │   ├── Cmp.Modules.Events.Infrastructure/    # Outbox, distribución, Dead Letter
│   │   │   └── Cmp.Modules.Events.PublicApi/
│   │   ├── Audit/
│   │   │   ├── Cmp.Modules.Audit.Domain/
│   │   │   ├── Cmp.Modules.Audit.Application/
│   │   │   ├── Cmp.Modules.Audit.Infrastructure/     # Append-only, hash chaining
│   │   │   └── Cmp.Modules.Audit.PublicApi/
│   │   ├── Notifications/
│   │   │   ├── Cmp.Modules.Notifications.Domain/
│   │   │   ├── Cmp.Modules.Notifications.Application/
│   │   │   ├── Cmp.Modules.Notifications.Infrastructure/
│   │   │   └── Cmp.Modules.Notifications.PublicApi/
│   │   ├── Privacy/
│   │   │   ├── Cmp.Modules.Privacy.Domain/
│   │   │   ├── Cmp.Modules.Privacy.Application/
│   │   │   ├── Cmp.Modules.Privacy.Infrastructure/
│   │   │   └── Cmp.Modules.Privacy.PublicApi/
│   │   ├── Documents/
│   │   │   ├── Cmp.Modules.Documents.Domain/
│   │   │   ├── Cmp.Modules.Documents.Application/
│   │   │   ├── Cmp.Modules.Documents.Infrastructure/ # Implementa DocumentStorage (S3/MinIO)
│   │   │   └── Cmp.Modules.Documents.PublicApi/
│   │   ├── SecurityIncidents/
│   │   │   ├── Cmp.Modules.SecurityIncidents.Domain/
│   │   │   ├── Cmp.Modules.SecurityIncidents.Application/
│   │   │   ├── Cmp.Modules.SecurityIncidents.Infrastructure/
│   │   │   └── Cmp.Modules.SecurityIncidents.PublicApi/
│   │   └── Administration/
│   │       ├── Cmp.Modules.Administration.Domain/
│   │       ├── Cmp.Modules.Administration.Application/
│   │       ├── Cmp.Modules.Administration.Infrastructure/
│   │       └── Cmp.Modules.Administration.PublicApi/
│   │
│   ├── api/
│   │   └── Cmp.Api/                           # Host .NET 10 Web API (composición, sin lógica)
│   │       ├── Program.cs
│   │       ├── appsettings.json
│   │       └── Cmp.Api.csproj
│   └── worker/
│       └── Cmp.Worker/                        # Host .NET Background Worker (composición, sin lógica)
│           ├── Program.cs
│           ├── appsettings.json
│           └── Cmp.Worker.csproj
│
├── tests/
│   ├── architecture/
│   │   └── Cmp.ArchitectureTests/             # NetArchTest: fronteras entre módulos y capas
│   ├── modules/                               # Pruebas de dominio y aplicación por módulo
│   │   ├── Cmp.Modules.Companies.Tests/
│   │   ├── Cmp.Modules.Identity.Tests/
│   │   └── ...                                # Un proyecto de pruebas por módulo
│   ├── integration/
│   │   └── Cmp.IntegrationTests/              # API + PostgreSQL real (Testcontainers), RLS, Outbox
│   └── contracts/
│       └── Cmp.ContractTests/                 # OpenAPI y JSON Schema: compatibilidad y drift
│
├── contracts/
│   ├── openapi/
│   │   ├── v1/                                # Especificaciones OpenAPI publicadas (fuente de verdad)
│   │   │   ├── cmp-api.v1.yaml
│   │   │   └── changelog.md
│   │   └── rules/                             # Reglas de linting (Spectral) y compatibilidad (oasdiff)
│   └── events/
│       ├── v1/                                # JSON Schema por tipo de evento (Sección 11.4)
│       │   ├── UserDeactivated.v1.json
│       │   ├── UserRoleChanged.v1.json
│       │   ├── LicenseActivated.v1.json
│       │   ├── LicenseSuspended.v1.json
│       │   ├── SubscriptionRenewed.v1.json
│       │   ├── CompanySuspended.v1.json
│       │   ├── ProductModuleChanged.v1.json
│       │   └── envelope.v1.json               # Sobre común: eventId, eventType, occurredAt, ...
│       └── rules/                             # Validación de compatibilidad de esquemas
│
├── docs/
│   ├── architecture/                          # Este documento y sus sucesores (02–17)
│   ├── adr/                                   # Decisiones de Arquitectura (Sección 6.4)
│   ├── domain/                                # Reglas de negocio por módulo
│   ├── data-model/                            # Modelo de datos y relaciones
│   ├── api/                                   # Guías de uso de la API
│   ├── events/                                # Catálogo de eventos y semántica
│   ├── security/                              # Seguridad e incidentes
│   ├── integrations/                          # Guías de integración para productos satélite
│   ├── deployment/                            # Despliegue y operación
│   └── runbooks/                              # Operación y respuesta a incidentes
│
├── deploy/
│   ├── compose/                               # Entorno local de desarrollo (PostgreSQL, MinIO, OTel)
│   │   └── docker-compose.yml
│   ├── staging/                               # Manifiestos y valores de Staging
│   ├── production/                            # Manifiestos y configuración de Producción
│   └── migrations/                            # Scripts y política de migraciones (compatibles hacia atrás)
│
├── scripts/
│   ├── generate-clients.sh                    # Generación de cliente TS desde OpenAPI
│   ├── validate-contracts.sh                  # Validación de contratos; oasdiff compara con base publicada
│   ├── verify-audit-chain.ps1                 # Verificación del encadenamiento de hashes de auditoría
│   └── seed-dev.sql                           # Datos de desarrollo anonimizados
│
├── .github/
│   └── workflows/                             # CI/CD (Sección 20.2): build, test, staging, producción
├── Directory.Build.props                      # Propiedades comunes de compilación .NET
├── Directory.Packages.props                   # Central Package Management (versiones únicas)
├── .editorconfig
├── .gitignore
└── README.md
```

### 3.2. Convenciones de nombres

**Proyectos .NET 10:**

| Patrón | Uso | Ejemplo |
|---|---|---|
| `Cmp.Modules.<Dominio>.Domain` | Entidades, value objects, eventos de dominio, reglas de negocio. Sin dependencias de infraestructura. | `Cmp.Modules.Licenses.Domain` |
| `Cmp.Modules.<Dominio>.Application` | Casos de uso, comandos/consultas, validaciones, puertos (interfaces) hacia infraestructura. | `Cmp.Modules.Subscriptions.Application` |
| `Cmp.Modules.<Dominio>.Infrastructure` | EF Core, repositorios, clientes externos, implementación del Outbox. | `Cmp.Modules.BillingDocuments.Infrastructure` |
| `Cmp.Modules.<Dominio>.PublicApi` | Contratos públicos en memoria: interfaces de servicio, Integration Events, DTOs de integración. Único punto de consumo entre módulos. | `Cmp.Modules.Licenses.PublicApi` |
| `Cmp.BuildingBlocks.*` | Paquetes compartidos sin lógica de negocio de dominio. | `Cmp.BuildingBlocks.Infrastructure` |
| `Cmp.Api`, `Cmp.Worker` | Hosts de composición. Referencian los módulos y ensamblan DI. | `Cmp.Api` |
| `Cmp.ArchitectureTests` | Pruebas de arquitectura (NetArchTest). | — |

Reglas de denominación complementarias:

- Los nombres de dominio usan PascalCase (`BillingDocuments` es la excepción aceptada por ser el nombre canónico del módulo de la Sección 3.4).
- Los proyectos de pruebas siguen el patrón `<ProyectoBajoPrueba>.Tests`.
- El frontend usa `kebab-case` para folders de features y `PascalCase` para componentes React.
- Ningún proyecto de módulo referencia directamente `Cmp.Api` o `Cmp.Worker`; la dependencia es siempre en sentido inverso (los hosts referencian módulos).
- **Endpoints HTTP descentralizados:** cada módulo expone sus propios Minimal API endpoints mediante un método de extensión `Map<Dominio>Endpoints(this IEndpointRouteBuilder)` en su capa de presentación/infraestructura; `Cmp.Api` solo los invoca durante la composición (detalle en la Sección 4.1).

### 3.3. Reglas de dependencias del monorepo

| Origen | Puede referenciar | No puede referenciar |
|---|---|---|
| `*.Domain` | `Cmp.BuildingBlocks.Domain` | Cualquier otro proyecto (incluida su propia `Application`/`Infrastructure`) |
| `*.Application` | Su `Domain`, `Cmp.BuildingBlocks.*`, `PublicApi` de otros módulos | `Infrastructure` de cualquier módulo (ni la propia) |
| `*.Infrastructure` | Su `Application` y `Domain`, `Cmp.BuildingBlocks.*` | `Infrastructure` o `Domain` de otros módulos |
| `*.PublicApi` | `Cmp.BuildingBlocks.Contracts` | Cualquier proyecto interno de su módulo o de otros |
| `Cmp.Api` / `Cmp.Worker` | `*.Application` y `*.Infrastructure` de todos los módulos | — (es el único punto de composición) |
| `src/frontend` | Contratos generados desde `/contracts` | Código de backend |

Estas reglas se hacen cumplir automáticamente con las pruebas de arquitectura de la Sección 4.5 y en CI/CD (Sección 20.2 de la constitución).



---

## 4. Arquitectura interna del Modular Monolith

### 4.1. Estructura interna de cada módulo

Cada uno de los 16 dominios de la Sección 3.4 de la constitución (`Companies`, `Identity`, `Authorization`, `Products`, `Modules`, `Subscriptions`, `BillingDocuments`, `Licenses`, `Integrations`, `Events`, `Audit`, `Notifications`, `Privacy`, `Documents`, `SecurityIncidents`, `Administration`) se estructura con cuatro proyectos:

```text
Cmp.Modules.<Dominio>/
├── Domain/            # Entidades, value objects, eventos de dominio, reglas invariantes
├── Application/       # Casos de uso (comandos/consultas), puertos, validación
├── Infrastructure/    # EF Core, repositorios, adaptadores, implementación de puertos
└── PublicApi/         # Contratos públicos: interfaces de servicio + Integration Events
```

Responsabilidades por capa:

| Capa | Contenido | Prohibiciones |
|---|---|---|
| `Domain` | Entidades con identidad, value objects, eventos de dominio, invariantes. Persistencia ignorante (POCO). | Referenciar EF Core, HTTP, o cualquier capa superior. |
| `Application` | Comandos/consultas (mediador), handlers, validación de entrada, definición de puertos (`IDocumentStorage`, `IEventOutbox`, etc. se definen donde se consumen). | Lógica de negocio de otro módulo; acceso directo a `DbContext` de otro módulo. |
| `Infrastructure` | `DbContext` del módulo, configuraciones de EF, repositorios, adaptadores de S3/MinIO, clientes HTTP, implementación del Outbox. | Referenciar `Domain`/`Infrastructure` de otros módulos. |
| `PublicApi` | Interfaces de servicio (`ILicensesApi`), records de Integration Events, tipos de integración. Sin lógica. | Contener lógica de negocio o dependencias de infraestructura. |

**Exposición de endpoints HTTP (descentralizada):** cada módulo expone sus propios endpoints mediante Minimal APIs a través de un método de extensión `Map<Dominio>Endpoints(this IEndpointRouteBuilder app)` definido en su capa de presentación/infraestructura (p. ej. `Cmp.Modules.Licenses.Infrastructure/LicensesEndpoints.cs`). El host `Cmp.Api` no concentra la definición de endpoints: únicamente invoca `app.MapLicensesEndpoints()`, `app.MapSubscriptionsEndpoints()`, etc. durante la composición. Esto mantiene la propiedad del contrato HTTP dentro del módulo que lo implementa, sin crear dependencias cruzadas.

### 4.2. Reglas estrictas de acoplamiento entre módulos

1. **Prohibición de referencias directas entre proyectos `Infrastructure` de distintos módulos.** Ningún `Cmp.Modules.X.Infrastructure` referencia `Cmp.Modules.Y.*` para `X ≠ Y`.
2. **Prohibición de referencias directas entre proyectos `Domain` de distintos módulos.** Un dominio solo conoce sus propios tipos y los de `Cmp.BuildingBlocks.Domain`.
3. **Comunicación entre módulos exclusivamente mediante contratos públicos:**
   - **Public Module APIs (en memoria):** interfaces definidas en `Cmp.Modules.<Y>.PublicApi`, implementadas por el módulo `Y` y consumidas por `X` vía inyección de dependencias. Ejemplo: `Subscriptions` consulta `ILicensesApi` de `Licenses` para validar cobertura antes de activar una licencia.
   - **Integration Events (en memoria):** records inmutables publicados por un módulo y consumidos por otros mediante handlers suscritos en el host de composición. El módulo emisor no conoce a sus consumidores.
   - **Mediators:** los casos de uso se invocan mediante comandos/consultas de mediador; un módulo nunca invoca servicios internos de otro módulo directamente.
4. **Efectos persistentes entre módulos solo vía Transactional Outbox:** cuando un cambio de negocio debe notificarse a otros módulos o a productos satélite, el módulo emisor persiste el evento en el Outbox dentro de la misma transacción (Sección 11.5). Los consumidores (otros módulos vía Worker, o distribución a webhooks) procesan de forma idempotente.
5. **Sin tablas cruzadas:** un módulo nunca consulta tablas de otro módulo mediante SQL directo ni mediante `DbContext` ajeno. Si necesita datos de otro dominio, los obtiene por su `PublicApi` o por eventos sincronizados en su propio esquema (read model local).
6. **Sin estado compartido en memoria** entre módulos (Sección 2.4 de este documento y Sección 3.3 de la constitución).

### 4.3. Flujo de comunicación entre módulos

```mermaid
sequenceDiagram
    participant Sub as Subscriptions (Application)
    participant Lic as Licenses (PublicApi)
    participant Out as Outbox (Events)
    participant WK as CMP Worker
    participant Aud as Audit (PublicApi)

    Note over Sub: Pago confirmado de factura
    Sub->>Lic: ILicensesApi.GetCoveragePeriods(subscriptionId)
    Lic-->>Sub: Períodos de cobertura vigentes
    Sub->>Sub: Persiste renovación + evento en Outbox (misma transacción)
    Sub->>Out: INSERT outbox (LicenseActivated)
    Note over WK: Procesa Outbox
    WK->>Aud: Registra auditoría (hash chaining)
    WK->>WK: Distribuye webhook HMAC a productos
```

Reglas del flujo:

- La consulta en memoria a `PublicApi` es de **solo lectura** y no abre transacciones propias: se ejecuta dentro de la transacción del módulo invocante.
- Los Integration Events en memoria se despachan tras `SaveChangesAsync` dentro del mismo scope; los handlers no inician transacciones propias.
- Todo efecto hacia otros módulos o hacia productos satélite se materializa como registro de Outbox, garantizando atomicidad entre estado y evento (Sección 11.5).

### 4.4. Módulos transversales

Tres módulos son transversales y su `PublicApi` es consumida por todos los demás:

| Módulo | Contrato público principal | Consumidores |
|---|---|---|
| `Audit` | `IAuditRecorder.RecordAsync(AuditEntry)` | Todos los módulos (operaciones relevantes, Sección 7 de la constitución) |
| `Authorization` | `IPermissionEvaluator.IsAllowedAsync(context)` | API (pipeline de autorización), Worker (autorización de jobs) |
| `Events` | `IOutboxWriter.Enqueue(event)` | Todos los módulos que emiten eventos de integración |

`Identity` es un módulo especial: expone `IIdentityApi` (validación de identidad y membresías) y `ITokenService` para la emisión de tokens contextuales, pero **no** expone credenciales ni MFA fuera del módulo.

### 4.5. Pruebas de arquitectura automatizadas (NetArchTest)

Proyecto `tests/architecture/Cmp.ArchitectureTests` con **NetArchTest.Rules**. Las pruebas se ejecutan en CI/CD y su fallo bloquea la integración (Sección 22.3 de la constitución).

```csharp
using NetArchTest.Rules;
using Xunit;

namespace Cmp.ArchitectureTests;

public class ModuleBoundaryTests
{
    private static readonly string[] ModuleNames =
    [
        "Companies", "Identity", "Authorization", "Products", "Modules",
        "Subscriptions", "BillingDocuments", "Licenses", "Integrations",
        "Events", "Audit", "Notifications", "Privacy", "Documents",
        "SecurityIncidents", "Administration"
    ];

    private const string BaseNamespace = "Cmp.Modules";

    [Fact]
    public void Domain_Should_Not_Depend_On_Other_Layers()
    {
        var result = Types.InAssembly(typeof(Cmp.Modules.Licenses.Domain.License).Assembly)
            .That().ResideInNamespace($"{BaseNamespace}.Licenses.Domain")
            .ShouldNot().HaveDependencyOnAny(
                "Cmp.Modules.Licenses.Application",
                "Cmp.Modules.Licenses.Infrastructure",
                "Cmp.Modules.Licenses.PublicApi")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Infrastructure_Should_Not_Reference_Other_Modules()
    {
        var result = Types.InAssembly(typeof(Cmp.Modules.Licenses.Infrastructure.LicensesDbContext).Assembly)
            .That().ResideInNamespace($"{BaseNamespace}.Licenses.Infrastructure")
            .ShouldNot().HaveDependencyOnAny(
                "Cmp.Modules.Companies",
                "Cmp.Modules.Identity",
                "Cmp.Modules.Authorization",
                "Cmp.Modules.Products",
                "Cmp.Modules.Modules",
                "Cmp.Modules.Subscriptions",
                "Cmp.Modules.BillingDocuments")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Application_Should_Not_Reference_Infrastructure()
    {
        var result = Types.InAssembly(typeof(Cmp.Modules.Subscriptions.Application.SubscriptionsModule).Assembly)
            .That().ResideInNamespace($"{BaseNamespace}.Subscriptions.Application")
            .ShouldNot().HaveDependencyOn("Cmp.Modules.Subscriptions.Infrastructure")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void PublicApi_Should_Not_Depend_On_Internal_Layers()
    {
        var result = Types.InAssembly(typeof(Cmp.Modules.Licenses.PublicApi.ILicensesApi).Assembly)
            .That().ResideInNamespace($"{BaseNamespace}.Licenses.PublicApi")
            .ShouldNot().HaveDependencyOnAny(
                "Cmp.Modules.Licenses.Domain",
                "Cmp.Modules.Licenses.Application",
                "Cmp.Modules.Licenses.Infrastructure")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    private static string FormatFailures(TestResult result) =>
        "Fronteras de arquitectura violadas: " + string.Join(", ", result.FailingTypeNames ?? []);
}
```

> El código anterior es ilustrativo de la intención de las pruebas; la implementación final parametrizará las aserciones sobre la lista `ModuleNames` para cubrir los 16 módulos. Las reglas invariantes que deben cumplirse son:
>
> 1. `Domain` de un módulo no referencia nada salvo `Cmp.BuildingBlocks.Domain`.
> 2. `Infrastructure` de un módulo no referencia `Domain`/`Infrastructure` de otros módulos.
> 3. `Application` no referencia `Infrastructure` (ni la propia ni la de otros módulos).
> 4. `PublicApi` no expone tipos de `Domain` ni de `Infrastructure`.
> 5. `Cmp.Api`/`Cmp.Worker` son los únicos que referencian todos los módulos.
> 6. Ningún módulo referencia `Cmp.Api` ni `Cmp.Worker`.

### 4.6. Pruebas de arquitectura en CI/CD

El proyecto `Cmp.ArchitectureTests` se ejecuta en el pipeline de CI (Sección 20.2) junto con las pruebas unitarias. Un fallo de frontera impide la integración. Las reglas se mantienen en un único archivo `ModuleBoundaryTests.cs` con una lista canónica de módulos, de modo que agregar un módulo nuevo exige actualizar la lista y, con ello, una decisión consciente de fronteras.

---

## 5. Persistencia multi-tenant y RLS en PostgreSQL

### 5.1. Organización de esquemas

Una única base de datos PostgreSQL (Sección 4.2 de la constitución). Un esquema por módulo, con prefijo `cmp_`:

| Esquema | Módulo |
|---|---|
| `cmp_companies` | Companies |
| `cmp_identity` | Identity |
| `cmp_authorization` | Authorization |
| `cmp_products` | Products |
| `cmp_modules` | Modules |
| `cmp_subscriptions` | Subscriptions |
| `cmp_billing` | BillingDocuments |
| `cmp_licenses` | Licenses |
| `cmp_integrations` | Integrations |
| `cmp_events` | Events (Outbox, Dead Letter, cursores) |
| `cmp_audit` | Audit (append-only, hash chaining) |
| `cmp_notifications` | Notifications |
| `cmp_privacy` | Privacy |
| `cmp_documents` | Documents (solo metadatos + SHA-256) |
| `cmp_security_incidents` | SecurityIncidents |
| `cmp_administration` | Administration |

Reglas de esquema:

- Cada tabla multi-tenant incluye la columna `company_id uuid NOT NULL` con índice líder `(company_id, ...)`.
- Las políticas RLS se declaran por tabla: `USING (company_id = current_setting('app.current_company_id')::uuid)`.
- Las tablas globales (catálogo de productos, configuración de plataforma) no llevan RLS por `CompanyId` y solo son accesibles a través de los roles autorizados.
- `cmp_audit` es append-only: sin `UPDATE`/`DELETE` para la aplicación, con encadenamiento de hashes (Sección 14 de la constitución).
- Todos los timestamps son `timestamptz` en UTC (Sección 23.5).

### 5.2. Roles de base de datos

| Rol | Uso | RLS |
|---|---|---|
| `cmp_app` | Conexiones de la API | Sujeto a RLS; recibe `app.current_company_id` por transacción |
| `cmp_worker` | Conexiones del Worker | Sujeto a RLS; fija `app.current_company_id` por unidad de trabajo según el mensaje procesado |
| `cmp_admin_bypass` | Exclusivamente operaciones administrativas globales auditadas (CMP Admin) | Bypass lógico vía `app.bypass_rls = on`, con auditoría obligatoria |
| `cmp_migrator` | Migraciones en CI/CD | Sin RLS; solo accesible desde el pipeline de migraciones |

`cmp_admin_bypass` no es un atributo `BYPASSRLS` de rol de PostgreSQL: es una variable de sesión que las políticas RLS evalúan explícitamente, de modo que cada uso queda registrado en auditoría y puede deshabilitarse sin tocar roles.

### 5.3. Contexto de sesión multi-tenant

Cada transacción fija dos variables de sesión:

| Variable | Valores | Propósito |
|---|---|---|
| `app.current_company_id` | UUID de la empresa del contexto | Discriminador primario + predicado RLS |
| `app.bypass_rls` | `on` / `off` (predeterminado `off`) | Solo para CMP Admin y Worker en operaciones globales, con auditoría |

### 5.4. Mecanismo técnico en .NET 10 (EF Core)

La inyección del contexto se realiza con un `DbTransactionInterceptor` que ejecuta `set_config(..., is_local => true)` dentro de la transacción abierta por EF Core. Esto es obligatorio: `SET LOCAL` en PostgreSQL solo surte efecto dentro de un bloque transaccional activo, por lo que un interceptor de conexión (que se ejecuta antes de que exista transacción) no garantiza transaccionalidad. Al engancharse a `TransactionStarted`, el contexto se fija dentro del bloque transaccional y muere con él (commit o rollback):

```csharp
// Cmp.BuildingBlocks.Infrastructure/TenantSessionInterceptor.cs
public sealed class TenantSessionInterceptor : DbTransactionInterceptor
{
    private readonly ITenantContextAccessor _tenantAccessor;

    public TenantSessionInterceptor(ITenantContextAccessor tenantAccessor)
        => _tenantAccessor = tenantAccessor;

    public override void TransactionStarted(DbTransaction transaction, TransactionStartedEventData eventData)
        => ApplyTenantContext(transaction);

    public override Task TransactionStartedAsync(
        DbTransaction transaction, TransactionStartedEventData eventData, CancellationToken ct = default)
    {
        ApplyTenantContext(transaction);
        return Task.CompletedTask;
    }

    private void ApplyTenantContext(DbTransaction transaction)
    {
        var tenant = _tenantAccessor.Current;

        if (tenant.IsPlatformAdmin)
        {
            // CMP Admin: bypass explícito, siempre auditado (Sección 14).
            // is_local = true: el valor muere con la transacción.
            Execute(transaction,
                "SELECT set_config('app.bypass_rls', 'on', true)");
            return;
        }

        if (tenant.CompanyId is { } companyId)
        {
            // Consulta parametrizada: sin interpolación de strings (previene inyección SQL).
            Execute(transaction,
                "SELECT set_config('app.current_company_id', @id, true)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = companyId });
        }
        else
        {
            // Sin contexto de empresa: RLS bloquea todo acceso multi-tenant por defecto.
            Execute(transaction,
                "SELECT set_config('app.current_company_id', @id, true)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = Guid.Empty });
        }
    }

    private static void Execute(DbTransaction transaction, string command, params NpgsqlParameter[] parameters)
    {
        using var cmd = transaction.Connection!.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = command;
        cmd.Parameters.AddRange(parameters);
        cmd.ExecuteNonQuery();
    }
}
```

Puntos clave del mecanismo:

- **`DbTransactionInterceptor` (`TransactionStarted`/`TransactionStartedAsync`), no `DbConnectionInterceptor`:** `SET LOCAL`/`set_config(..., true)` solo surte efecto dentro de un bloque transaccional activo; fijar el contexto al abrir la conexión (fuera de transacción) no protege nada y se pierde al iniciar la transacción real.
- **`set_config(..., is_local => true)`** (equivalente transaccional de `SET LOCAL`): el contexto vive solo dentro de la transacción actual; al hacer commit o rollback, PostgreSQL lo descarta. No hay fuga de contexto entre requests que reutilizan conexiones del pool.
- **Consultas parametrizadas** (`NpgsqlParameter` con `NpgsqlDbType.Uuid`): nunca se interpola el `CompanyId` en el SQL, eliminando el vector de inyección.
- **Fuente del contexto:** `ITenantContextAccessor` resuelve el `CompanyId` desde el claim `company_id` del JWT contextual (nunca desde parámetros del frontend, Sección 4.2 de la constitución). En el Worker, el contexto se fija por unidad de trabajo a partir del evento o mensaje procesado.
- **Defensa en profundidad:** la aplicación filtra siempre por `CompanyId` en sus consultas (primera capa); RLS es la segunda capa que protege ante errores de consulta, inyección o bugs de repositorio.
- **Auditoría del bypass:** cada transacción con `app.bypass_rls = on` genera un registro de auditoría con actor, motivo y correlación (Sección 14).

### 5.5. Configuración de DbContext por módulo

```csharp
// Cmp.BuildingBlocks.Infrastructure/CmpDbContextBase.cs
public abstract class CmpDbContextBase(DbContextOptions options, ITenantContextAccessor tenantAccessor)
    : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(new TenantSessionInterceptor(tenantAccessor));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName); // p. ej. "cmp_licenses"
        // Toda entidad multi-tenant hereda de ITenantEntity (CompanyId)
        // y recibe el índice (CompanyId, Id) + política RLS vía migración.
    }
}
```

### 5.6. Migración de RLS (ejemplo)

```sql
-- Aplicado por el pipeline de migraciones (deploy/migrations)
ALTER TABLE cmp_licenses.licenses ENABLE ROW LEVEL SECURITY;
ALTER TABLE cmp_licenses.licenses FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON cmp_licenses.licenses
    USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
           OR current_setting('app.bypass_rls', true) = 'on');

-- La tabla de auditoría no admite bypass de escritura parcial:
ALTER TABLE cmp_audit.audit_entries ENABLE ROW LEVEL SECURITY;
CREATE POLICY audit_insert_only ON cmp_audit.audit_entries
    FOR INSERT WITH CHECK (true);
-- Sin política de SELECT/UPDATE/DELETE para la aplicación: append-only real.
```

### 5.7. Dapper y acceso SQL directo

Cuando un caso de uso requiera SQL crudo (reportes, operaciones del Outbox), se reutiliza la misma conexión/transacción de EF Core y se ejecuta `SET LOCAL` dentro de ella; nunca se abre una conexión sin contexto. El helper `TenantDbConnectionFactory` de `Cmp.BuildingBlocks.Infrastructure` garantiza que toda conexión recibida ya tenga las variables fijadas. Las pruebas de integración (Testcontainers) verifican que una consulta sin `app.current_company_id` no retorna filas de otras empresas.

### 5.8. Pruebas obligatorias de aislamiento

En `Cmp.IntegrationTests` (Testcontainers con PostgreSQL real):

1. Un usuario de la empresa A no puede leer ni escribir filas de la empresa B (RLS activo).
2. Una consulta sin `app.current_company_id` fijado no retorna filas multi-tenant.
3. `app.bypass_rls = on` sin registro de auditoría asociado hace fallar la prueba.
4. El Worker procesa un evento de la empresa B sin poder tocar filas de la empresa A.
5. `cmp_audit.audit_entries` rechaza `UPDATE` y `DELETE` desde el rol de aplicación.



---

## 6. Contratos agnósticos y documentación en el monorepo

### 6.1. Ubicación de los contratos

Los contratos son **artefactos versionados del monorepo** (Secciones 11.1 y 21 de la constitución), no salidas efímeras de compilación:

| Artefacto | Ubicación | Fuente de verdad |
|---|---|---|
| OpenAPI | `contracts/openapi/v1/cmp-api.v1.yaml` | Especificación escrita a mano; el código la implementa y los tests verifican conformidad |
| JSON Schema de eventos | `contracts/events/v1/<EventType>.v1.json` | Especificación escrita a mano + sobre común `envelope.v1.json` |
| Reglas de compatibilidad | `contracts/openapi/rules/`, `contracts/events/rules/` | Configuración de Spectral y oasdiff |
| Cliente TypeScript del frontend | `src/frontend/src/shared/api/` (generado) | Regenerado desde OpenAPI; nunca editado a mano |
| Changelog de contratos | `contracts/openapi/v1/changelog.md` | Actualizado en cada PR que toca contratos |

### 6.2. Flujo de generación y validación

```mermaid
flowchart LR
    DEV["PR modifica<br/>contrato o endpoint"] --> LINT["Spectral lint<br/>(reglas de /contracts/*/rules)"]
    LINT --> DIFF["oasdiff / compatibilidad<br/>de JSON Schema"]
    DIFF -->|"cambio incompatible"| NEWV["Exige nueva versión<br/>(v2, Sección 11.1)"]
    DIFF -->|"cambio compatible"| GEN["Genera cliente TS<br/>(scripts/generate-clients.sh)"]
    GEN --> TESTS["Cmp.ContractTests:<br/>conformidad código ↔ contrato"]
    TESTS --> MERGE["Merge a main"]
    MERGE --> PUB["Publica contratos<br/>en /contracts (tag de release)"]
```

Reglas del flujo:

1. **Contrato primero:** un cambio de API o de evento comienza editando la especificación en `/contracts`; la implementación se ajusta al contrato, no al revés (Sección 21.4, Specification-Driven Development).
2. **Validación automática en CI:** `scripts/validate-contracts.sh` ejecuta `Cmp.ContractTests`, Spectral cuando está instalado y `oasdiff` cuando está instalado y se define `OASDIFF_BASE_SPEC` con la última especificación publicada. La línea base inicial no tiene una versión previa que comparar.
3. **Conformidad bidireccional:** `Cmp.ContractTests` verifica que la implementación .NET cumple el OpenAPI publicado (generación de spec desde la app en modo test y diff contra la publicada) y que los eventos emitidos validan contra su JSON Schema.
4. **Versionado por URL:** `/api/v1/` con múltiples versiones simultáneas durante transiciones (Sección 11.1); los eventos llevan `schemaVersion` en el sobre común (Sección 11.4).
5. **Publicación:** los contratos aprobados se etiquetan con la release y se publican en el portal técnico (documentación Markdown del monorepo, Sección 12 de la constitución).

### 6.3. Estructura de ADRs

Las Decisiones de Arquitectura viven en `docs/adr/` con numeración secuencial y estado controlado:

```text
docs/adr/
├── 0000-adr-template.md
├── 0001-modular-monolith-architecture.md
├── 0002-postgresql-rls-multi-tenancy.md
├── 0003-global-identity-contextual-tokens.md
├── 0004-transactional-outbox-and-worker.md
├── 0005-crypto-shredding-audit-immutability.md
├── 0006-s3-object-storage-no-bytea.md
├── 0007-exclusion-of-monetary-fiscal-data.md
├── 0008-signed-license-leases-offline-tolerance.md
└── 0009-uuid-v7-and-strict-utc.md
```

Plantilla obligatoria (`0000-adr-template.md`):

```markdown
# ADR-NNNN: <Título de la decisión>

- **Estado:** Propuesta | Aceptada | Sustituida por ADR-XXXX | Obsoleta
- **Fecha:** YYYY-MM-DD
- **Decisores:** <roles>
- **Secciones de constitution.md afectadas:** <números>

## Contexto
<Problema, restricciones normativas y fuerzas en juego.>

## Decisión
<Decisión adoptada, en voz pasiva/futura como el resto de la especificación.>

## Consecuencias
<Positivas, negativas y riesgos aceptados.>

## Cumplimiento normativo
<Referencia explícita a las secciones de constitution.md v0.2.1 que esta decisión implementa o afecta.>
```

Reglas de gobernanza de ADRs:

- Los cambios arquitectónicos, de seguridad y de reglas de negocio requieren un ADR y aprobación explícita del propietario (Sección 21.4 de la constitución).
- Un ADR aceptado no se edita: se sustituye por uno nuevo que lo marca como `Sustituida`.
- Cada documento de arquitectura 02–17 referenciará los ADRs que le aplican.

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 3.1 Modular Monolith con procesos independientes | Secciones 2.1, 3.1, 4 |
| 3.2 Tecnologías (React+TS, .NET 10, PostgreSQL, S3/MinIO, OpenAPI, JSON Schema, OTel) | Secciones 2.1, 3.1, 6 |
| 3.3 Sin estado compartido en memoria; escalado horizontal | Secciones 2.4, 3.3 |
| 3.4 Separación inicial de dominios (16 módulos) | Secciones 3.1, 4.1 |
| 4.2 BD compartida + CompanyId + RLS obligatorio | Sección 5 (completa) |
| 6.2/6.3 Identidad global, tokens contextuales | Secciones 2.2, 4.4, 5.4 |
| 7.5 Deny-overrides y techo de capacidades | Sección 4.4 (`IPermissionEvaluator`) |
| 11.4–11.6 Eventos, Outbox, webhooks HMAC | Secciones 2.3, 4.2, 6.1, 6.2 |
| 11.7–11.8 Leases 72 h, tokens 5–15 min, Push Revocation, Sync Digest | Secciones 2.1, 2.3 |
| 13.1 DocumentStorage S3/MinIO, metadatos + SHA-256 | Secciones 2.1, 3.1, 5.1 |
| 14 Auditoría append-only + hash chaining + sin PII | Secciones 5.1, 5.6 |
| 20.1–20.2 Tres entornos, CI/CD con Staging | Secciones 3.1 (deploy/), 4.6 |
| 21.1–21.3 Monorepo, GitHub Flow, documentación Markdown | Sección 3 |
| 22.1–22.3 Pruebas obligatorias y calidad | Secciones 4.5, 4.6, 5.8 |
| 23.5 UTC estricto (`timestamptz`) | Sección 5.1 |

**Criterio de avance:** este documento queda sujeto a revisión de arquitectura. Su aprobación habilita el inicio del Punto 2 de la Sección 26 (Modelo de datos y relaciones).

---

**Fin de la Especificación de Arquitectura N.º 01 — CMP v0.2.1**



