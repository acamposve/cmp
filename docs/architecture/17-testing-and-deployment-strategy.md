# CMP — Estrategia de Pruebas y Despliegue

**Especificación de Arquitectura N.º 17**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–16 (Aprobados)
**Estado:** Propuesta para revisión de arquitectura
**Alcance:** Punto 17 de la Sección 26 (Cierre de Fase de Diseño) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. Pirámide de pruebas, umbrales de cobertura y controles de calidad (Secciones 22.1, 22.2 y 22.3)
3. Gestión de los tres entornos independientes y datos de prueba (Sección 20.1)
4. Pipeline CI/CD, GitHub Flow y flujo de promoción (Secciones 20.2, 21.2 y 21.4)
5. Protocolo de migraciones sin downtime y checklist de cierre de fase de diseño (Secciones 20.2 y 26)
6. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo de la **Estrategia de Pruebas, Calidad de Código, Entornos y Pipeline CI/CD** de CMP, conforme a las Secciones 20, 21 y 22 de la constitución v0.2.1 y a los Documentos 01–16 (Aprobados). Cubre:

- La pirámide de pruebas con los 5 proyectos de prueba del monorepo y los umbrales de cobertura bloqueantes (Secciones 22.1 y 22.2).
- Las puertas automáticas de calidad de código (formateo, análisis estático, vulnerabilidades, dependencias, licencias, complejidad, duplicación, secretos) (Sección 22.3).
- La matriz estricta de los tres entornos independientes y la política de datos de prueba (Sección 20.1).
- El pipeline CI/CD completo con GitHub Flow, el flujo de promoción entre entornos y el rollback automático (Secciones 20.2, 21.2 y 21.4).
- El protocolo de migraciones sin downtime y el checklist de cierre de la fase de diseño (Sección 26).

Este documento **no** redefine: los contratos de API/eventos (Docs 09/10), la infraestructura de despliegue (Doc 15, Aprobado) ni el frontend (Doc 16, Aprobado); los consolida en la estrategia de pruebas y despliegue.

El estado de provisionamiento, las puertas de Staging/Production y las acciones externas pendientes se detallan en el [runbook de Go-Live](../operations/GO-LIVE.md).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Tres entornos independientes (BD, credenciales, secretos, configuración); sin datos reales de clientes en Development sin anonimización y autorización; validación en Staging obligatoria antes de Production | 20.1 |
| R2 | CI/CD: compilación, pruebas automáticas, despliegue automático en Development, Staging con validación de migraciones e integración, aprobación obligatoria para Production, despliegue gradual, health checks, rollback automático | 20.2 |
| R3 | Migraciones compatibles hacia atrás | 20.2 |
| R4 | Monorepo privado propietario con límites modulares claros | 21.1 |
| R5 | GitHub Flow: main protegida, ramas cortas, PRs, revisión, pruebas automáticas | 21.2 |
| R6 | Specification-Driven Development: requisitos → contratos → criterios → escenarios → implementación → validación → actualización documental; cambios arquitectónicos/seguridad/reglas de negocio con aprobación explícita del propietario | 21.4 |
| R7 | Pruebas unitarias y de integración automáticas en CI/CD | 22.1 |
| R8 | Cobertura: Dominio ≥ 80 %, Aplicación ≥ 80 %, Infraestructura y Presentación sin umbral obligatorio | 22.2 |
| R9 | Controles automáticos de calidad (formateo, análisis estático, vulnerabilidades, dependencias, licencias, complejidad, duplicación, deuda); problemas críticos impiden integración/despliegue | 22.3 |
| R10 | Sin PII ni datos Restringidos en logs ni fixtures (Secciones 14 y 17.1); UTC estricto; UUID v7 | 14, 17.1, 23.5, 24.1 |

---

## 2. Pirámide de pruebas, umbrales de cobertura y controles de calidad (Secciones 22.1, 22.2 y 22.3)

### 2.1. Los 5 proyectos de prueba del monorepo (Secciones 22.1 y 21.1)

```mermaid
flowchart TD
    AT["Cmp.ArchitectureTests<br/>(NetArchTest: límites modulares, capas, RLS, sin importes)"]
    UT["Cmp.Modules.*.Tests<br/>(unitarias: dominio y aplicación)"]
    IT["Cmp.IntegrationTests<br/>(Testcontainers: PostgreSQL + MinIO reales)"]
    CT["Cmp.ContractTests<br/>(Spectral + oasdiff + JSON Schema)"]
    E2E["src/frontend/e2e<br/>(Playwright)"]
    BASE["Pirámide: base amplia de unitarias → integración → contratos → E2E"]
    BASE --> AT
    BASE --> UT
    BASE --> IT
    BASE --> CT
    BASE --> E2E
```

| Proyecto | Alcance | Herramientas | Ejecución |
|---|---|---|---|
| **`Cmp.ArchitectureTests`** | Reglas arquitectónicas verificables: límites modulares (Doc 01, Sección 4.5), dependencias permitidas, RLS en tablas multi-tenant, sin PII en DTOs de eventos, sin campos monetarios en dashboard, sin tokens en Web Storage (Doc 16) | NetArchTest.Rules | Cada PR (bloqueante) |
| **`Cmp.Modules.*.Tests`** | Pruebas unitarias de dominio y aplicación por módulo (las matrices U* de los Docs 04–15) | xUnit, NSubstitute/Moq, `TimeProvider` para tiempo controlado | Cada PR (bloqueante) |
| **`Cmp.IntegrationTests`** | Integración con **Testcontainers: PostgreSQL y MinIO reales** (RLS real, particiones, triggers, advisory locks, Outbox con `FOR UPDATE SKIP LOCKED`) | Testcontainers, Respawn | Cada PR (bloqueante) |
| **`Cmp.ContractTests`** | Compatibilidad de contratos: OpenAPI (`cmp-api.v1.yaml`) y JSON Schema de eventos (Doc 10) | **Spectral** (lint de OpenAPI), **oasdiff** (breaking changes), validadores JSON Schema | Cada PR (bloqueante) |
| **`src/frontend/e2e`** | Flujos E2E del frontend (Doc 16, Sección 5.2) | Playwright | PRs de frontend + suite nocturna en Staging |

Reglas de la pirámide:

1. **Unitarias e integración obligatorias y automáticas** (Sección 22.1): ambas se ejecutan en CI en cada PR; ninguna se ejecuta "solo local".
2. **Testcontainers con dependencias reales** (Sección 22.1): las pruebas de integración corren contra PostgreSQL real (RLS, particiones, triggers, `pg_advisory_xact_lock`) y MinIO real (SSE, versionado); jamás mocks de base de datos para las reglas de aislamiento.
3. **Las matrices de pruebas de los Docs 04–16 son la especificación:** cada documento define sus matrices U*/I*; este documento define dónde y cómo se ejecutan y qué es bloqueante.
4. **Las pruebas E2E cubren los flujos críticos** (Doc 16, Sección 5.2): login multi-empresa, switch-context, step-up MFA, visualizador PDF, aislamiento por rol.

### 2.2. Umbrales de cobertura bloqueantes (Sección 22.2)

| Capa | Umbral | Bloqueante en CI |
|---|---|---|
| **`Domain`** | **Mínimo 80 %** | **Sí** (Sección 22.2: "dominio: mínimo 80 %") |
| **`Application`** | **Mínimo 80 %** | **Sí** (Sección 22.2) |
| `Infrastructure` | Sin umbral numérico obligatorio | Cubierta por pruebas de integración (Testcontainers) y E2E |
| `Presentation` (API endpoints / Frontend) | Sin umbral numérico obligatorio | Cubierta por pruebas de integración y E2E (Doc 16, Sección 5.2) |

Reglas de cobertura:

1. **80 % bloqueante en Domain y Application** (Sección 22.2): la cobertura se mide por capa (coverlet + ReportGenerator); un PR que baje Domain o Application por debajo del 80 % **no se integra** (Sección 22.3: "los problemas críticos deberán impedir la integración").
2. **Infrastructure y Presentation sin umbral numérico** (Sección 22.2: "sin umbral obligatorio"), pero **no sin pruebas**: las reglas críticas de infraestructura (RLS, cadena de auditoría, Crypto-Shredding, Outbox) están cubiertas por las pruebas de integración bloqueantes definidas en los Docs 04–15.
3. **La cobertura se mide por módulo** (`Cmp.Modules.*.Domain`, `Cmp.Modules.*.Application`), no como promedio global: un módulo nuevo no puede "esconderse" detrás del promedio.
4. **Exclusiones explícitas:** migraciones, DTOs de contratos generados y `Program.cs` quedan fuera del cómputo; cualquier otra exclusión exige aprobación documentada.

### 2.3. Puertas automáticas de calidad de código (Sección 22.3)

Controles automáticos en CI (Sección 22.3); **los problemas críticos impiden la integración o el despliegue según su severidad**:

| Control | Herramienta | Umbral / regla | Bloqueante |
|---|---|---|---|
| **Formateo** | `dotnet format --verify-no-changes` / ESLint + Prettier (frontend) | Cualquier divergencia | Sí (PR) |
| **Análisis estático** | Roslyn Analyzers (`TreatWarningsAsErrors`), `dotnet build` sin warnings | Cualquier warning | Sí (PR) |
| **Vulnerabilidades (paquetes)** | `dotnet list package --vulnerable`, `npm audit --audit-level=high` | Vulnerabilidad crítica/alta | Sí (PR) |
| **Contenedores** | Trivy (imágenes API/Worker/frontend) | CVE crítico/alto | Sí (CD) |
| **Dependencias obsoletas** | Renovate/Dependabot + reporte semanal | Informativo | No (reporte) |
| **Licencias de terceros** | Verificador de licencias (allow-list) | **Prohibición de licencias copyleft virales (GPL/AGPL) en código propietario** (Sección 21.1: "código propietario") | Sí (PR) |
| **Complejidad ciclomática** | Analizadores (umbral inicial: 15 por método) | Exceso → refactor o justificación | Sí (PR) |
| **Duplicación** | Umbral inicial: < 3 % duplicación en Domain/Application | Exceso → bloqueante | Sí (PR) |
| **Deuda técnica** | Registro de supresiones (`#pragma`/`SuppressMessage`) con justificación en el PR | Sin justificación → bloqueante | Sí (PR) |
| **Escaneo de secretos** | Gitleaks / GitHub secret scanning en el repositorio | Cualquier secreto | Sí (PR) — Doc 14, Sección 2.2 |

Reglas de calidad:

1. **Licencias copyleft virales prohibidas** (Sección 21.1: "código propietario"): ninguna dependencia GPL/AGPL (o equivalente viral) puede entrar al monorepo; la verificación de licencias es bloqueante en CI (Sección 22.3: "licencias").
2. **Problemas críticos impiden la integración** (Sección 22.3): vulnerabilidades críticas, secretos filtrados, rotura de reglas de arquitectura y fallos de cobertura detienen el merge; los problemas menores generan deuda técnica registrada con plazo.
3. **El escaneo de secretos es doble:** en cada PR (Gitleaks) y continuo (secret scanning del proveedor); un secreto filtrado dispara rotación de emergencia (Doc 14, Sección 2.3) e incidente (Doc 14, Sección 4).
4. **La deuda técnica se mide y se gestiona** (Sección 22.3: "deuda técnica"): reporte visible por sprint; la deuda crítica bloquea el release.

---

## 3. Gestión de los tres entornos independientes y datos de prueba (Sección 20.1)

### 3.1. Matriz de los tres entornos independientes (Sección 20.1)

Cada entorno tiene **base de datos, credenciales, secretos y configuración independientes** (Sección 20.1):

| Aspecto | **Development** | **Staging** (Pre-producción / Validación) | **Production** |
|---|---|---|---|
| Base de datos | PostgreSQL dedicado (local/contenedor o instancia dev) | PostgreSQL HA dedicado (misma topología que producción, Doc 15, Sección 2.2) | Clúster PostgreSQL HA multi-AZ (Doc 15, Sección 2.2) |
| Credenciales | Independientes (jamás las de staging/producción) | Independientes | Independientes |
| Secretos | Variables de entorno / secret files locales (Doc 14, Sección 2.2) | Secret Manager dedicado (identidad de carga por componente) | Secret Manager dedicado (identidad por componente, Doc 14, Sección 2.2) |
| Buckets S3 | MinIO local (Testcontainers) | Bucket dedicado (SSE, versionado) | Bucket redundante multi-AZ + bucket de respaldos cross-account (Doc 15, Sección 3.1) |
| URLs | `https://dev.cmp.example` (o localhost) | `https://staging.cmp.example` | `https://app.cmp.example` |
| Datos | **Sintéticos deterministas** (`scripts/seed-dev.sql`) | **Sintéticos o anonimizados certificados** | Datos reales (con todas las protecciones) |
| Despliegue | Automático tras merge a `main` (Sección 20.2) | Automático tras CI verde + validación de migraciones (Sección 20.1) | **Aprobación manual obligatoria** (Sección 20.2) |
| Observabilidad | Local (OTel collector local) | Completa (Doc 15, Sección 4) | Completa + alertas (Doc 15, Sección 4.3) |
| Rate limiting / WAF | Permisivo (para desarrollo) | Modo monitorización → bloqueo | Modo bloqueo (Doc 14, Sección 3.1) |

Reglas de entornos:

1. **Aislamiento total** (Sección 20.1): ninguna credencial, secreto, bucket ni URL se comparte entre entornos; las credenciales de Development son independientes e inútiles fuera de su entorno (Doc 14, Sección 2.2).
2. **Staging espejo de Production** (Sección 20.1): misma topología (multi-AZ, PostgreSQL HA, PgBouncer), misma configuración de seguridad (WAF en modo monitorización) y misma versión de infraestructura; es la **puerta obligatoria de validación** (Sección 20.1: "no se permitirá promover cambios a Producción sin validación previa en Staging").
3. **Development es el entorno de iteración:** despliegue automático tras cada merge (Sección 20.2); puede romperse sin impacto; se re-seedea con datos sintéticos a demanda.

### 3.2. Política estricta de datos de prueba (Sección 20.1)

**Prohibición absoluta de usar datos reales de clientes en `Development` o `Staging` sin anonimización certificada y autorización explícita** (Sección 20.1: "no se utilizarán datos reales de clientes en Desarrollo sin anonimización y autorización"):

| Regla | Detalle |
|---|---|
| **Prohibición absoluta** | Ningún dato real de clientes (PII, facturas, documentos) en Development o Staging **sin anonimización certificada y autorización explícita** del propietario (Sección 20.1) |
| **Datasets sintéticos deterministas** | `scripts/seed-dev.sql` genera datasets sintéticos deterministas (empresas, usuarios, membresías, suscripciones, facturas de prueba) reproducibles en cualquier entorno |
| **Anonimización certificada** | Si se requiere realismo, los datos se anonimizan con proceso certificado (PII sustituida por valores sintéticos irreversibles, referencias por UUID v7 conservadas) y con **autorización explícita** registrada |
| **Sin PII en fixtures** (Secciones 14 y 17.1) | Los fixtures de pruebas jamás contienen PII real ni datos Restringidos (tokens, claves, secretos); los fixtures usan datos sintéticos con UUID v7 |
| **Staging se re-seedea** | Staging se re-seedea con datasets sintéticos tras cada despliegue mayor; jamás se copia la base de producción |

Reglas de datos de prueba:

1. **Jamás copiar producción a entornos inferiores** (Sección 20.1): ni completas ni parciales; la única vía es anonimización certificada + autorización explícita (y aun así, preferencia por datos sintéticos).
2. **`scripts/seed-dev.sql` es determinista:** genera siempre el mismo dataset (UUIDs v7 fijos de prueba, empresas/usuarios sintéticos) para que las pruebas E2E y de integración sean reproducibles.
3. **Los fixtures respetan las mismas reglas que producción:** sin PII en logs (Sección 14), sin datos Restringidos (Sección 17.1), UTC estricto (Sección 23.5).
4. **La anonimización certificada usa el pipeline de Privacy** (Doc 13): cualquier uso de datos anonimizados se registra y audita.

---

## 4. Pipeline CI/CD, GitHub Flow y flujo de promoción (Secciones 20.2, 21.2 y 21.4)

### 4.1. GitHub Flow (Sección 21.2)

| Regla | Implementación |
|---|---|
| **`main` protegida** (Sección 21.2) | Sin pushes directos; solo merges de PR con CI verde y revisión aprobada |
| **Ramas cortas por funcionalidad** (Sección 21.2) | `feature/<módulo>-<descripción>`, vida ≤ 3 días; rebase contra `main` antes del merge |
| **Pull Requests con revisión obligatoria** (Sección 21.2) | Mínimo 1 aprobación (2 para cambios de seguridad/arquitectura, Sección 21.4) |
| **Pruebas automáticas en cada PR** (Sección 21.2) | Stage CI completo (Sección 4.2) como requisito de merge |
| **Contratos con evaluación de compatibilidad** (Sección 21.4) | `oasdiff` bloquea breaking changes de OpenAPI/JSON Schema sin versión mayor (Doc 09/10) |

### 4.2. Diagrama del pipeline CI/CD (Sección 20.2)

```mermaid
flowchart TD
    DEV["Desarrollador: rama corta + PR (GitHub Flow, Sección 21.2)"] --> CI
    subgraph CI["Stage CI — en cada PR (bloqueante)"]
        B["Build + Format/Lint<br/>(dotnet format, ESLint+Prettier)"]
        A["NetArchTest<br/>(Cmp.ArchitectureTests)"]
        UT["Unit Tests<br/>(cobertura ≥ 80 % Domain/Application)"]
        CT["ContractTests<br/>(Spectral + oasdiff + JSON Schema)"]
        IT["Integration Tests<br/>(Testcontainers PostgreSQL + MinIO)"]
        SEC["Security/License Scan<br/>(vulnerabilidades, licencias, secretos)"]
        B --> A --> UT --> CT --> IT --> SEC
    end
    CI -->|"merge a main"| CD1
    subgraph CD1["Stage CD → Development (automático, Sección 20.2)"]
        D1["Despliegue automático + migraciones + smoke tests"]
    end
    CD1 --> CD2
    subgraph CD2["Stage CD → Staging (puerta obligatoria, Sección 20.1)"]
        S1["Migraciones expand-and-contract (Sección 5.1)"]
        S2["Suite completa de integración"]
        S3["Pruebas E2E Playwright (Doc 16)"]
        S4{"Staging aprobado?"}
        S1 --> S2 --> S3 --> S4
    end
    CD2 -->|"Sí"| CD3
    CD2 -->|"No"| RB["Bloqueo de promoción<br/>(jamás a Production sin Staging, Sección 20.1)"]
    subgraph CD3["Stage CD → Production (Sección 20.2)"]
        P1["Aprobación manual obligatoria<br/>(doble aprobación para arquitectura/seguridad/reglas, Sección 21.4)"]
        P2["Despliegue gradual rolling/canary<br/>+ /health/ready (Doc 15, Sección 2.3)"]
        P3{"Health checks OK y 5xx < 1 %?"}
        P2 --> P3
    end
    P3 -->|"Sí"| OK["Release completo"]
    P3 -->|"Fallo"| RB2["Rollback automático (Sección 20.2)"]
```

Reglas del pipeline:

1. **Stage CI en cada PR** (Sección 20.2): build + formateo/lint + `NetArchTest` + unitarias (cobertura ≥ 80 % Domain/Application, Sección 22.2) + `ContractTests` (OpenAPI/JSON Schema) + integración (Testcontainers) + escaneo de seguridad/licencias/secretos; todo bloqueante (Sección 22.3).
2. **Despliegue automático en Development** (Sección 20.2: "despliegue automático en Desarrollo"): tras merge a `main`, con smoke tests post-despliegue.
3. **Staging es la puerta obligatoria** (Sección 20.1): ejecución de migraciones *expand-and-contract*, suite completa de integración y pruebas E2E Playwright; **ningún artefacto puede promoverse a `Production` sin haber aprobado `Staging`** (Sección 20.1: "no se permitirá promover cambios a Producción sin validación previa en Staging").
4. **Aprobación manual obligatoria para Production** (Sección 20.2: "aprobación obligatoria para Producción"); **doble aprobación** para cambios arquitectónicos, de seguridad o de reglas de negocio (Sección 21.4: "requerirán aprobación explícita del propietario").
5. **Despliegue gradual con health checks y rollback automático** (Sección 20.2): rolling/canary con verificación de `/health/ready` (Doc 15, Sección 2.3); **rollback automático** ante fallo de health checks o pico de errores 5xx (Sección 20.2: "rollback automático ante fallos definidos"; Doc 15, Sección 2.3).
6. **Migraciones compatibles hacia atrás** (Sección 20.2): expand-and-contract (Sección 5.1); ninguna migración rompe la versión anterior durante el despliegue gradual.

### 4.3. Flujo de promoción de artefactos

| Etapa | Disparador | Contenido |
|---|---|---|
| **CI (PR)** | Cada PR | Build, format/lint, `NetArchTest`, unitarias (≥ 80 % Domain/Application), `ContractTests`, integración (Testcontainers), security/license scan |
| **CD → Development** | Merge a `main` | Despliegue automático + migraciones + smoke tests (Sección 20.2) |
| **CD → Staging** | CI verde en `main` | Migraciones expand-and-contract + suite completa de integración + E2E Playwright (Sección 20.1) |
| **CD → Production** | **Aprobación manual** tras Staging aprobado | Despliegue gradual (rolling/canary) + `/health/ready` + rollback automático (Sección 20.2) |

Reglas de promoción:

1. **El mismo artefacto se promueve** (build once, deploy many): la imagen construida en CI se promueve Development → Staging → Production sin recompilar; solo cambia la configuración (Sección 20.1).
2. **Staging valida migraciones e integración** (Sección 20.1: "toda migración de base de datos y suite de pruebas de integración deberá validarse en Staging antes de promover a Producción").
3. **La promoción a Production exige doble control:** aprobación manual (Sección 20.2) + doble aprobación para cambios arquitectónicos/seguridad/reglas de negocio (Sección 21.4).
4. **El rollback automático** (Sección 20.2) revierte a la versión anterior ante fallo de health checks o pico de 5xx (Doc 15, Sección 2.3); las migraciones expand-and-contract garantizan compatibilidad con la versión anterior (Sección 5.1).

---

## 5. Protocolo de migraciones sin downtime y checklist de cierre de fase de diseño (Secciones 20.2 y 26)

### 5.1. Protocolo de migraciones expand-and-contract (Sección 20.2)

Las migraciones de base de datos **deben permitir despliegues compatibles con versiones anteriores** (Sección 20.2), siguiendo el patrón *expand-and-contract* (Doc 02):

1. **Expand:** la migración agrega estructuras nuevas (columnas nullable, tablas nuevas, índices `CONCURRENTLY`) sin modificar ni eliminar nada que use la versión vigente; el código antiguo sigue funcionando.
2. **Deploy:** el código nuevo se despliega gradualmente (rolling/canary, Sección 4.2); ambas versiones conviven sobre el esquema expandido.
3. **Contract (post-adopción):** una vez que ninguna instancia usa la estructura antigua, una migración posterior elimina lo obsoleto (columnas, índices, constraints); jamás en el mismo release que el expand.
4. **Rol `cmp_migrator`:** las migraciones se ejecutan con un rol dedicado de mínimo privilegio (solo DDL sobre esquemas de CMP, jamás DML de negocio ni acceso a datos de clientes); las credenciales viven en el Secret Manager (Doc 14, Sección 2.2) y su uso queda auditado (Doc 11).
5. **Particiones mensuales de auditoría:** el `AuditPartitionManager` (Doc 11, Sección 5.2) crea la partición del mes siguiente como parte del protocolo; una migración jamás toca particiones históricas ni deshabilita triggers (Doc 11, Sección 6.2).
6. **Verificación post-migración:** tras cada migración en Staging/Production se ejecutan: verificación de la cadena de auditoría (Doc 11, Sección 4.3), smoke tests de `/health/ready` (Doc 15, Sección 2.3) y verificación de RLS (prueba canaria de aislamiento por empresa).

Reglas del protocolo:

1. **Expand-and-contract obligatorio** (Sección 20.2: "las migraciones de base de datos deberán permitir despliegues compatibles con versiones anteriores"): el contrato (Doc 02) define el patrón; este documento define su ejecución en el pipeline.
2. **Ninguna migración destructiva en el mismo release que el cambio de código:** la eliminación de estructuras (contract) se programa en un release posterior, tras verificar que ninguna instancia usa lo viejo.
3. **El rol `cmp_migrator` es el único que ejecuta DDL** en Staging/Production; la aplicación (`cmp_app`) y el Worker (`cmp_worker`) jamás ejecutan DDL.
4. **Toda migración se valida en Staging antes de Production** (Sección 20.1); una migración fallida en Staging bloquea la promoción (Sección 4.2).

### 5.2. Checklist de cierre de fase de diseño (Sección 26)

La Sección 26 exige completar el diseño detallado mediante especificaciones independientes antes de implementar. Tabla maestra consolidada de los 17 documentos:

| # | Documento | Estado | Contenido esencial |
|---|---|---|---|
| 01 | Arquitectura general y monorepo | Aprobado | Monolito modular, 16 módulos, contratos en memoria, estructura del monorepo |
| 02 | Modelo de datos y relaciones | Aprobado | Esquemas PostgreSQL, RLS, UUID v7, expand-and-contract |
| 03 | Companies y aislamiento | Aprobado | Empresas, membresías, RLS, suspensión |
| 04 | Identity y autenticación | Aprobado | Identidad global, JWT contextuales, MFA, Argon2id, Crypto-Shredding (claves) |
| 05 | Roles y autorización | Aprobado | Roles del sistema, roles personalizados, permisos efectivos |
| 06 | Products y módulos | Aprobado | Catálogo, capacidades, aprobación de capacidades |
| 07 | Subscriptions y licencias | Aprobado | Ciclo de vida, leases firmados, Push Revocation |
| 08 | Billing y mora | Aprobado | Facturas externas, mora, suspensión, reactivación |
| 09 | API e integraciones | Aprobado | M2M, capacidades, rotación de secretos, OpenAPI |
| 10 | Events y sincronización | Aprobado | Outbox, webhooks firmados, Dead Letter, Sync Digest |
| 11 | Audit y logging | Aprobado | Cadena de hashes, sanitizador, particiones, retención |
| 12 | Document management | Aprobado | Metadatos, pipeline PDF, proxy autenticado, cuotas |
| 13 | Privacy y protección de datos | Aprobado | Consentimientos, ARCO/GDPR, Crypto-Shredding, respaldos |
| 14 | Security e incidentes | Aprobado | Clasificación, secretos, perímetro, incidentes |
| 15 | Operations e infraestructura | Aprobado | SLO/RPO/RTO, HA, respaldos, OTel, notificaciones, dashboard |
| 16 | Frontend administrativo | Aprobado | SPA, portales, sesión segura, regionalización, visualizador PDF |
| 17 | Estrategia de pruebas y despliegue | Este documento | Pirámide, cobertura, entornos, CI/CD, migraciones |

**Protocolo de Specification-Driven Development (Sección 21.4)** que regirá el arranque de la implementación módulo por módulo:

| Paso | Actividad | Artefacto |
|---|---|---|
| 1. Requisitos | Historia de usuario / regla de negocio trazada al documento del módulo | Backlog |
| 2. Contratos | OpenAPI / JSON Schema / contrato en memoria (Doc 01, Sección 4.2) | `contracts/` |
| 3. Criterios de aceptación | Criterios verificables derivados de las matrices de pruebas del documento | PR description |
| 4. Escenarios de prueba | Casos U*/I* aplicables + nuevos escenarios | Proyectos de prueba (Sección 2.1) |
| 5. Implementación | Código tras aprobar 1–4 (Sección 26: "no comenzar a desarrollar un módulo hasta que su especificación... haya sido revisada y aprobada") | Monorepo |
| 6. Validación | CI completo + revisión + Staging (Sección 20.1) | Pipeline (Sección 4) |
| 7. Actualización documental | ADR + actualización del documento de arquitectura afectado (Sección 21.3) | `docs/` |

Reglas del protocolo:

1. **Ningún módulo se implementa sin especificación aprobada** (Sección 26: "no comenzar a desarrollar un módulo hasta que su especificación, contratos, reglas de negocio, criterios de aceptación y pruebas hayan sido revisados y aprobados"): los 17 documentos de esta serie constituyen esa especificación.
2. **El orden de implementación sigue la Sección 26** (módulo por módulo, empezando por Companies/Identity/Authorization como núcleo del aislamiento), con los contratos (Doc 09/10) y la infraestructura transversal (Docs 11, 14, 15) como prerrequisitos.
3. **Los cambios menores se aprueban por PR** (Sección 21.4); los cambios arquitectónicos, de seguridad o de reglas de negocio exigen aprobación explícita del propietario (Sección 21.4) y actualización del documento de arquitectura correspondiente.
4. **Los contratos se evalúan por compatibilidad** (Sección 21.4): `oasdiff`/JSON Schema bloquean breaking changes sin versión mayor (Sección 4.1).
5. **Con la aprobación de este documento 17, la fase de diseño queda cerrada** (Sección 26): los 17 documentos de arquitectura estarán aprobados y la implementación puede iniciar módulo por módulo bajo Specification-Driven Development.

---

## 6. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 20.1 Tres entornos independientes; sin datos reales sin anonimización/autorización; Staging obligatorio | Sección 3 |
| 20.2 CI/CD completo; despliegue automático en Development; aprobación para Production; despliegue gradual; health checks; rollback automático; migraciones compatibles | Secciones 4.2, 4.3, 5.1 |
| 21.1 Monorepo propietario; límites modulares; prohibición de licencias virales | Secciones 2.1, 2.3 |
| 21.2 GitHub Flow: main protegida, ramas cortas, PRs, revisión, pruebas automáticas | Sección 4.1 |
| 21.3 Documentación Markdown en el monorepo (ADR, arquitectura) | Sección 5.2 |
| 21.4 Specification-Driven Development; aprobación explícita para cambios arquitectónicos/seguridad/reglas | Secciones 4.2, 5.2 |
| 22.1 Pruebas unitarias e integración automáticas en CI/CD | Sección 2.1 |
| 22.2 Cobertura: Dominio ≥ 80 %, Aplicación ≥ 80 %; Infraestructura/Presentación sin umbral | Sección 2.2 |
| 22.3 Controles automáticos de calidad; problemas críticos impiden integración/despliegue | Sección 2.3 |
| 26 Criterio de inicio de implementación (especificaciones aprobadas) | Sección 5.2 |
| 14 / 17.1 Sin PII ni datos Restringidos en fixtures y logs | Sección 3.2 |
| 23.5 UTC estricto en fixtures | Sección 3.2 |
| 24.1 UUID v7 en datos sintéticos | Sección 3.2 |

**Criterio de avance:** este documento cierra la fase de diseño (Sección 26). Con su aprobación, los 17 documentos de arquitectura quedan completos y la implementación de CMP puede iniciar módulo por módulo bajo el protocolo de Specification-Driven Development (Sección 21.4).

---

**Fin de la Especificación de Arquitectura N.º 17 — CMP v0.2.1**

