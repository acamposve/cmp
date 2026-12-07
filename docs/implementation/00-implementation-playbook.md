# Central Management Platform (CMP) — Playbook de Implementación (SDD)

**Versión:** 1.0  
**Base Normativa:** `constitution.md` v0.2.1 y Documentos de Arquitectura `01` al `17` (Aprobados)  
**Metodología:** Specification-Driven Development (SDD) + GitHub Flow  
**Propósito:** Reglas operativas, flujo de trabajo con agentes IA (Globant Coda) y puertas de calidad para la construcción de CMP.

---

## 1. Reglas de Oro (Invariantes No Negociables)

Cualquier código generado por humanos o agentes de IA (Globant Coda) que viole alguna de estas 10 reglas será rechazado automáticamente en revisión o CI/CD:

1. **Cero campos monetarios:** CMP no calcula, almacena ni muestra importes, monedas, impuestos, saldos ni métodos de pago (`constitution.md` §2.2, Doc 08, Doc 15).
2. **Cero binarios en PostgreSQL:** Prohibido el uso de columnas `BYTEA` para documentos. Todo PDF (máx. 10 MB) se almacena en Object Storage S3/MinIO detrás de `IDocumentStorage` (`constitution.md` §13.1, Doc 12).
3. **Aislamiento Multi-Tenant estricto:** Toda tabla multi-tenant lleva `company_id uuid NOT NULL`, filtro global en EF Core y Row-Level Security (`ENABLE` + `FORCE` + `NULLIF(current_setting('app.current_company_id', true), '')::uuid`) inyectado por `DbTransactionInterceptor` (`set_config`). Nunca confiar en un `CompanyId` enviado por el frontend (Doc 01, Doc 03).
4. **Fronteras del Modular Monolith:** Prohibidas las referencias cruzadas entre proyectos `Domain` o `Infrastructure` de distintos módulos. Prohibidas las Foreign Keys físicas entre esquemas `cmp_*` distintos. La comunicación entre módulos ocurre exclusivamente vía `PublicApi` (solo lectura) o `Transactional Outbox` (Doc 01, Doc 02).
5. **Auditoría Inmutable y Anti-PII:** `cmp_audit.audit_entries` es *append-only* particionado mensualmente, con encadenamiento criptográfico SHA-256 (`PreviousHash` + serialización canónica). Prohibido almacenar PII directa o datos `Restringidos` en logs, trazas OTel, eventos o payloads de auditoría (`AuditPayloadSanitizer` *fail-closed*, Doc 11).
6. **Crypto-Shredding:** La PII en `cmp_identity` se cifra con AES-256-GCM usando claves individuales por usuario en Secret Manager. El derecho al olvido destruye la clave individual sin tocar jamás `cmp_audit` (Doc 04, Doc 13).
7. **Tiempo y Tipos:** Todos los IDs son UUID v7 generados en aplicación. Todos los timestamps son `timestamptz` en UTC estricto. La presentación en frontend convierte UTC a la Zona Horaria Comercial Oficial con formato `DD/MM/YYYY` y números `1.234,56` (`constitution.md` §23, Doc 16).
8. **Seguridad de Sesión en Frontend:** Prohibido guardar tokens en `localStorage` o `sessionStorage`. El Access Token (5–15 min) vive solo en memoria; el Refresh Token global viaja en cookie `HttpOnly; Secure; SameSite=Strict` con protección CSRF (Doc 16).
9. **Contratos Primero (Contract-First):** Todo endpoint HTTP y evento JSON Schema se define primero en `/contracts` y se valida con `Cmp.ContractTests`, `Spectral` y `oasdiff` contra la última versión publicada cuando existe una base de comparación. El cliente TypeScript del frontend se genera automáticamente desde OpenAPI (Doc 01, Doc 09, Doc 10).
10. **Cobertura Mínima Obligatoria:** `Domain` ≥ 80 % y `Application` ≥ 80 % por módulo, bloqueante en CI (`constitution.md` §22.2, Doc 17).

---

## 2. Protocolo de Ejecución por Módulo (Ciclo SDD de 7 Pasos)

Ningún módulo se codifica de forma improvisada. Para cada ítem del Tracker (`01-implementation-tracker.md`), se ejecutará estrictamente este ciclo:

```mermaid
flowchart LR
    P1["1. Lectura Normativa<br/>(Doc Arquitectura + Constitution)"] --> P2["2. Contratos<br/>(OpenAPI / JSON Schema / PublicApi)"]
    P2 --> P3["3. Dominio & Aplicación<br/>(Entidades, VOs, Handlers)"]
    P3 --> P4["4. Pruebas Unitarias<br/>(Cobertura ≥ 80 % Domain/App)"]
    P4 --> P5["5. Infraestructura & DB<br/>(EF Core, Migración RLS, Endpoints)"]
    P5 --> P6["6. Pruebas Integración<br/>(Testcontainers PG + MinIO)"]
    P6 --> P7["7. Cierre & Tracker<br/>(CI Verde + Actualizar Tracker)"]
```

### Detalle de cada paso:
1. **Lectura Normativa:** Revisar `constitution.md` v0.2.1 y el Documento de Arquitectura específico (`docs/architecture/XX-*.md`) antes de crear archivos.
2. **Contratos Primero:** Actualizar `contracts/openapi/v1/cmp-api.v1.yaml` y/o `contracts/events/v1/*.json`. Definir las interfaces en `Cmp.Modules.<Dominio>.PublicApi`. Ejecutar `./scripts/validate-contracts.sh`.
3. **Dominio y Aplicación:** Implementar Agregados, Value Objects, Eventos de Dominio, Comandos, Queries y Validadores en `.Domain` y `.Application` sin dependencias de infraestructura.
4. **Pruebas Unitarias:** Implementar la matriz `U*` definida en el documento de arquitectura del módulo dentro de `tests/modules/Cmp.Modules.<Dominio>.Tests`. Verificar cobertura ≥ 80 %.
5. **Infraestructura y Persistencia:** Implementar `DbContext` (heredando de `CmpDbContextBase`), configuraciones EF Core, migraciones SQL compatibles hacia atrás (incluyendo `ENABLE/FORCE ROW LEVEL SECURITY` y políticas RLS), repositorios y Minimal APIs (`Map<Dominio>Endpoints`).
6. **Pruebas de Integración y Arquitectura:** Implementar la matriz `I*` usando Testcontainers (PostgreSQL y MinIO reales) en `Cmp.IntegrationTests` y verificar `Cmp.ArchitectureTests` (`NetArchTest`).
7. **Cierre y Actualización de Tracker:** Confirmar pipeline CI en verde, regenerar cliente TS si aplica (`./scripts/generate-clients.sh`) y marcar la tarea como `[x]` en `docs/implementation/01-implementation-tracker.md`.

---

## 3. Estrategia de Fases e Hitos (Waves)

La implementación se organiza en **5 Olas (Waves)** secuenciales para evitar dependencias circulares y permitir pruebas reales desde etapas tempranas:

* **Wave 0 — Cimientos del Monorepo y BuildingBlocks:** Estructura de solución `.NET 10`, paquetes transversales (`Domain`, `Application`, `Infrastructure`, `Contracts`, `EventContracts`, `Storage`), `TenantSessionInterceptor`, OpenTelemetry, entorno local `docker-compose` (PostgreSQL, MinIO, OTel), contratos base y pipeline CI.
* **Wave 1 — Núcleo de Aislamiento e Identidad (Core):** `Companies` (Doc 03), `Identity` (Doc 04) y `Authorization` (Doc 05). *Hito: Login multi-empresa, MFA, JWT contextuales, RLS activo y permisos efectivos funcionando.*
* **Wave 2 — Infraestructura Transversal:** `Audit` (Doc 11), `Events` (Doc 10) y `Documents` (Doc 12). *Hito: Cadena de hashes criptográficos verificable, Outbox con webhooks HMAC y proxy PDF seguro en MinIO.*
* **Wave 3 — Motor Comercial y Licenciamiento:** `Products` & `Modules` (Doc 06), `Subscriptions` & `Licenses` (Doc 07), `BillingDocuments` (Doc 08) e `Integrations` (Doc 09). *Hito: Ciclo completo de suscripción, facturas externas, mora automática, leases offline de 72h y Sync Digest.*
* **Wave 4 — Cumplimiento, Operación y Frontend:** `Privacy` (Doc 13), `SecurityIncidents` (Doc 14), `Notifications` & `Administration` (Doc 15), `Frontend SPA` (Doc 16) y `Hardening CI/CD & Staging` (Doc 17). *Hito: Sistema completo validado en Staging listo para Producción.*

---

## 4. Plantilla de Prompt Estándar para Globant Coda

Para delegar cualquier tarea del Tracker a Globant Coda, utiliza siempre esta estructura:

```markdown
Actúa como un Ingeniero de Software Senior especialista en .NET 10, Clean Architecture, PostgreSQL RLS y React + TypeScript.

Lee obligatoriamente:
1. `constitution.md` (v0.2.1)
2. `docs/implementation/00-implementation-playbook.md`
3. `docs/architecture/<DOCUMENTO_DEL_MODULO>.md`
4. `docs/implementation/01-implementation-tracker.md`

Tu tarea es implementar el ítem **[ID_TAREA - NOMBRE_TAREA]** siguiendo estrictamente el ciclo SDD de 7 pasos del Playbook:
- Respeta todas las invariantes (cero campos monetarios, cero BYTEA, cero PII en logs/auditoría, UUID v7, UTC timestamptz, RLS obligatorio).
- Crea/actualiza primero los contratos en `/contracts` y `PublicApi`.
- Implementa `Domain`, `Application`, `Infrastructure` (incluyendo migración SQL con políticas RLS y Minimal APIs) y todas las pruebas unitarias (`U*`) y de integración con Testcontainers (`I*`) especificadas en el documento de arquitectura.
- Verifica que la cobertura de `Domain` y `Application` supere el 80 % y que `Cmp.ArchitectureTests` pase sin errores.
- Al finalizar, actualiza el estado de la tarea en `docs/implementation/01-implementation-tracker.md` y muestra un resumen de los archivos creados/modificados y resultados de pruebas.
```

---

## 5. Flujo Git y Revisión (GitHub Flow)

* **Rama principal:** `main` protegida. Prohibido hacer push directo.
* **Nomenclatura de ramas:** `feat/W<wave>-<tarea>-<slug>` (ej. `feat/W1-T1.1-companies-module`).
* **Pull Requests:** Un PR por tarea del Tracker. Debe incluir evidencia de cobertura ≥ 80 % y pruebas de integración en verde.
* **Criterio de Aprobación:** Cambios de dominio/infraestructura requieren 1 revisión; cambios en seguridad, RLS, auditoría o contratos requieren doble aprobación (`constitution.md` §21.4).
---

## 6. Regla Obligatoria de GitHub Flow (W0-T6, Doc 17 §4.1)

1. **Prohibido hacer commits directos en `main`.** Toda modificación de `main` ocurre exclusivamente mediante Pull Request con todos los checks de CI en verde.
2. **Cada tarea del Tracker (`W*-T*`) inicia creando una rama corta desde `main`** con la nomenclatura `feat/<ID_TAREA>-<slug>` (ej. `feat/W0-T6-local-env-and-ci`, `feat/W1-T1-companies`).
3. **Integración a `main` exclusivamente vía PR** con todos los checks de CI en verde (Doc 17 §4.2).
4. **Bypass de emergencia:** únicamente el usuario `acamposve` (propietario) tiene permisos de bypass configurados en el Ruleset de `main`.
