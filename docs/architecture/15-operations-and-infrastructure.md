# CMP — Operación e Infraestructura

**Especificación de Arquitectura N.º 15**
**Base normativa:** `constitution.md` v0.2.1 (Aprobado) y Documentos de arquitectura 01–14 (Aprobados)
**Estado:** Aprobado
**Alcance:** Punto 15 de la Sección 26 (Próxima etapa) de la Especificación Maestra CMP

---

## Índice

1. Objetivo y alcance
2. SLO, RPO/RTO y topología de alta disponibilidad (Secciones 19.1 y 25.6)
3. Respaldos, PITR y pruebas periódicas de restauración (Secciones 19.2 y 25.6)
4. Observabilidad integral con OpenTelemetry y alertas (Secciones 19.3 y 25.6)
5. Módulos operativos: `Notifications` y `Administration` / Dashboard (Secciones 15.1 y 15.2)
6. Contratos públicos, endpoints REST y matriz de pruebas
7. Trazabilidad con constitution.md v0.2.1

---

## 1. Objetivo y alcance

Este documento detalla el diseño funcional y técnico completo de **Operación, Continuidad, Observabilidad y Notificaciones/Dashboard** de CMP, conforme a las Secciones 15, 19, 20 y 25.6 de la constitución v0.2.1 y a los Documentos 01–14 (Aprobados). Cubre:

- Los objetivos operativos iniciales (disponibilidad, RPO, RTO) y la topología de alta disponibilidad multi-AZ (Secciones 19.1 y 25.6).
- La estrategia de respaldos cifrados con PITR y el protocolo de pruebas periódicas de restauración (Sección 19.2).
- La observabilidad integral con OpenTelemetry (métricas RED, logs estructurados, trazas con `CorrelationId`) y la tabla de alertas críticas (Sección 19.3).
- El motor de notificaciones (`Cmp.Modules.Notifications`) con la separación entre transaccionales críticas y operativas configurables (Sección 15.1), y el dashboard administrativo (`Cmp.Modules.Administration`) sin métricas financieras (Sección 15.2).
- Los contratos públicos, endpoints REST y la matriz completa de pruebas.

Este documento **no** define: la estrategia de pruebas y despliegue completa (Punto 16 de la Sección 26, Documento 16), el frontend administrativo (Punto 16, Documento 16) ni la gestión de secretos (Doc 14, Sección 2.2, Aprobado).

El checklist operativo, las variables/secrets de despliegue y los bloqueos externos de Go-Live se mantienen en el [runbook de Go-Live](../operations/GO-LIVE.md).

### 1.1. Restricciones normativas vinculantes

| # | Restricción | Sección |
|---|---|---|
| R1 | Alta disponibilidad por redundancia de componentes críticos y recuperación automática; sin distribución geográfica inicial | 19.1 |
| R2 | Respaldos frecuentes, diarios, semanales; retención configurable; PITR; pruebas periódicas de restauración; cifrado; fuera del servidor principal | 19.2 |
| R3 | OpenTelemetry estándar: métricas, logs centralizados, trazas distribuidas, alertas, dashboards, CorrelationId | 19.3 |
| R4 | Notificaciones internas y por correo para CMP Admin; transaccionales críticas obligatorias y no desactivables para Company Administrators; preferencias solo para operativas de CMP Admin | 15.1 |
| R5 | Dashboard integral sin importes, ingresos, saldos ni métricas financieras; métricas de la lista de la Sección 15.2 | 15.2 |
| R6 | Cuotas configurables con alertas de capacidad; jamás eliminación automática de facturas originales | 19.5 |
| R7 | Tres entornos independientes; validación en Staging obligatoria antes de Producción; despliegue gradual con health checks y rollback automático | 20.1, 20.2 |
| R8 | Objetivos de disponibilidad, RPO/RTO, frecuencia y retención de respaldos, umbrales de alertas (valores iniciales aquí) | 25.6 |
| R9 | Sin PII ni datos Restringidos en logs (Secciones 14 y 17.1); UTC estricto; UUID v7 | 14, 17.1, 23.5, 24.1 |
| R10 | Sin notificaciones automáticas en operaciones documentales (Sección 13.5) | 13.5 |

---

## 2. SLO, RPO/RTO y topología de alta disponibilidad (Secciones 19.1 y 25.6)

### 2.1. Objetivos operativos iniciales (Sección 25.6)

| Objetivo | Valor inicial | Mecanismo de cumplimiento |
|---|---|---|
| **Disponibilidad (SLO)** | **99.9 % mensual** en Producción (≤ 43.8 min de indisponibilidad/mes) | Redundancia multi-AZ de API, Worker y PostgreSQL; failover automático; health checks |
| **RPO** (pérdida máxima de datos) | **≤ 5 minutos** | WAL archiving continuo + PITR (Sección 3.1) |
| **RTO** (tiempo de recuperación) | **≤ 30 minutos** | Failover automático de PostgreSQL (≤ 1 min) + reemplazo automático de nodos API/Worker (orquestador) + restauración desde PITR solo en desastre total |
| Latencia p99 (API) | ≤ 1.5 s | Presupuesto de latencia por endpoint; alerta (Sección 4.3) |
| Tasa de errores 5xx | < 1 % mensual | Alerta y post-mortem al superarse |

Reglas de los objetivos:

1. **Los valores son los objetivos iniciales** (Sección 25.6: "objetivos de disponibilidad, RPO y RTO"); su ajuste evolutivo y la medición formal del SLO (error budget) se gestionan en la operación.
2. **El SLO se mide sobre el endpoint de salud y las métricas RED** (Sección 4.3), excluyendo ventanas de mantenimiento programadas y comunicadas.
3. **RPO ≤ 5 min se cumple con WAL archiving continuo** (Sección 3.1): la pérdida máxima ante desastre del primario es el WAL aún no archivado.

### 2.2. Topología de despliegue multi-AZ (Sección 19.1)

Alta disponibilidad por redundancia de componentes críticos y recuperación automática (Sección 19.1), **sin distribución geográfica inicial** (Sección 19.1: "no se requiere infraestructura distribuida geográficamente inicialmente"):

```mermaid
flowchart TD
    subgraph Edge["Zona de borde (multi-AZ)"]
        LB["Balanceador de carga<br/>WAF + TLS 1.2/1.3 (Doc 14, Sección 3.1)"]
    end
    subgraph AZ1["Availability Zone 1"]
        API1["Cmp.Api #1 (stateless)"]
        WK1["Cmp.Worker #1 (stateless)"]
        PG1["PostgreSQL Primary"]
        PBS1["PgBouncer #1"]
    end
    subgraph AZ2["Availability Zone 2"]
        API2["Cmp.Api #2 (stateless)"]
        WK2["Cmp.Worker #2 (stateless)"]
        PGS["PostgreSQL Standby<br/>(sync/async + failover automático)"]
        PBS2["PgBouncer #2"]
    end
    S3["Object Storage S3 redundante<br/>(SSE, versionado, Doc 12)"]
    SM["Secret Manager<br/>(Doc 14, Sección 2.2)"]
    BK["Bucket de respaldos<br/>cross-account inmutable (Sección 3)"]
    LB --> API1
    LB --> API2
    API1 --> PBS1
    API2 --> PBS2
    WK1 --> PBS1
    WK2 --> PBS2
    PBS1 --> PG1
    PBS2 --> PG1
    PG1 -->|"WAL archiving continuo (≤ 5 min)"| BK
    PG1 -->|"Streaming replication"| PGS
    PGS -.->|"Failover automático → nuevo Primary"| PG1
    API1 --> S3
    API2 --> S3
    WK1 --> SM
    WK2 --> SM
```

Componentes y reglas:

| Componente | Configuración mínima | Recuperación |
|---|---|---|
| Balanceador + WAF | Redundante multi-AZ; TLS terminado en el edge (Doc 14, Sección 3.1) | Reemplazo automático por el proveedor |
| `Cmp.Api` | **Mínimo 2 instancias stateless** (escalado horizontal) | Health check fallido → reemplazo automático de la instancia (Sección 2.3); sin estado en disco |
| `Cmp.Worker` | **Mínimo 2 instancias stateless** | Coordinación sin duplicación de trabajo: `FOR UPDATE SKIP LOCKED` en el Outbox (Doc 10, Sección 4.2) y `pg_advisory_xact_lock` para jobs exclusivos (Doc 11, Sección 3.2); cualquier instancia puede morir sin perder trabajo |
| PostgreSQL HA | **Primary + Standby** (síncrono o asíncrono según costo/latencia) con **failover automático**; connection pooling vía **PgBouncer** (mode transaction) | Failover automático ≤ 1 min; RPO ≤ 5 min garantizado por WAL archiving (Sección 3.1) |
| Object Storage | S3 redundante multi-AZ, SSE, versionado (Doc 12, Sección 2.4) | Durabilidad del proveedor; replicación cross-region opcional |
| Secret Manager | Servicio gestionado multi-AZ (Doc 14, Sección 2.2) | Alta disponibilidad del proveedor |

Reglas de la topología:

1. **Componentes stateless** (Sección 19.1: "API redundante", "Worker recuperable"): todo estado vive en PostgreSQL y Object Storage; las instancias son reemplazables en cualquier momento.
2. **Failover automático de PostgreSQL** (Sección 19.1: "failover"): el standby asciende automáticamente; PgBouncer reconecta; la aplicación no requiere intervención.
3. **Worker coordinado, no duplicado:** los jobs del Worker usan `FOR UPDATE SKIP LOCKED` (Outbox, Doc 10) y advisory locks (Doc 11) para que N instancias trabajen sin duplicar ni perder trabajo (Sección 19.1: "Worker recuperable").
4. **Sin distribución geográfica inicial** (Sección 19.1): una región, múltiples AZ; la expansión multi-región queda fuera de alcance inicial.

### 2.3. Health checks y despliegue gradual (Secciones 19.1 y 20.2)

| Endpoint | Verifica | Uso |
|---|---|---|
| `GET /health/live` | Proceso vivo (sin dependencias) | El balanceador retira la instancia del pool si falla |
| `GET /health/ready` | **PostgreSQL** (query trivial con timeout), **Object Storage** (head bucket), **Secret Manager** (lectura de un secreto canario) | El orquestador no enruta tráfico ni promueve el despliegue si falla |

Reglas de salud y despliegue:

1. **`/health/ready` verifica las tres dependencias críticas** (PostgreSQL, Object Storage, Secret Manager) con timeout corto; un fallo marca la instancia no lista sin matar el proceso.
2. **Despliegue gradual** (Sección 20.2): rolling deployment instancia por instancia; cada nueva instancia debe pasar `/health/ready` antes de recibir tráfico.
3. **Rollback automático ante fallo de health checks** (Sección 20.2: "rollback automático ante fallos definidos"): si las instancias nuevas fallan los health checks (o la tasa de errores 5xx supera el umbral durante la ventana de observación), el despliegue se revierte automáticamente a la versión anterior.
4. **Aprobación obligatoria para Producción** (Sección 20.2): el despliegue a Producción exige aprobación humana; Staging se despliega automáticamente tras validar migraciones y pruebas de integración (Sección 20.1).
5. **Migraciones compatibles hacia atrás** (Sección 20.2): expand/contract; ninguna migración rompe la versión anterior durante el despliegue gradual.

---

## 3. Respaldos, PITR y pruebas periódicas de restauración (Secciones 19.2 y 25.6)

### 3.1. Matriz de respaldos (Sección 19.2)

Todos los respaldos son **cifrados** (Sección 19.2: "cifrado") y almacenados **fuera del servidor principal** (Sección 19.2: "almacenamiento fuera del servidor principal") en un **bucket cross-account con inmutabilidad** (Object Lock / WORM, cuenta separada de la de producción):

| Respaldo | Frecuencia | Retención | Contenido |
|---|---|---|---|
| **PITR (WAL continuo)** | Archivado continuo, **cada ≤ 5 minutos** | **7 días** | WAL segments → restauración a cualquier punto en tiempo de la ventana |
| **Respaldo diario automatizado** | Diario (base full + WAL) | **30 días** | Base completa cifrada + WAL para restauración consistente |
| **Respaldo semanal** | Semanal | **12 semanas** | Base completa cifrada, retención extendida |
| Object Storage (documentos) | Replicación nativa + versionado (Doc 12) | Según política de Doc 12 | Objetos con SSE; bucket de respaldo separado |

Reglas de los respaldos:

1. **Cifrados y fuera del servidor principal** (Sección 19.2): el bucket de respaldos vive en una **cuenta separada (cross-account)** con política de retención inmutable (Object Lock / inmutabilidad); ni un compromiso del servidor principal ni credenciales comprometidas pueden borrar los respaldos.
2. **PITR cada ≤ 5 minutos** (Sección 25.6: "frecuencia exacta de respaldos"): el archiving continuo de WAL garantiza RPO ≤ 5 min (Sección 2.1); la retención de 7 días cubre la detección tardía de corrupción lógica.
3. **Retención configurable** (Sección 19.2): 7 días (PITR) / 30 días (diario) / 12 semanas (semanal) son los valores iniciales (Sección 25.6); la purga vencida se audita.
4. **Los respaldos incluyen la PII cifrada por campo** (Doc 13, Sección 4.3): la destrucción de claves de Crypto-Shredding hace irrecuperable la PII incluso en respaldos restaurados.
5. **La cadena de auditoría viaja en el respaldo** (Doc 11): los respaldos incluyen `cmp_audit.audit_entries` íntegro; su verificación es parte del protocolo de restauración (Sección 3.2).

### 3.2. Protocolo trimestral de pruebas de restauración (Sección 19.2)

Pruebas periódicas de restauración **obligatorias y automatizadas** (Sección 19.2: "pruebas periódicas de restauración"), **trimestrales**, en **entorno aislado** (red separada, sin acceso a producción):

```mermaid
flowchart LR
    A["Backup diario / PITR<br/>(bucket cross-account)"] --> B["Restauración automatizada<br/>en entorno aislado"]
    B --> C{"Verificación 1:<br/>arranque consistente"}
    C --> D{"Verificación 2:<br/>cadena de hashes de<br/>cmp_audit.audit_entries en verde<br/>(Doc 11, Sección 4.3)"}
    D --> E{"Verificación 3:<br/>PII de usuarios con Crypto-Shredding<br/>irrecuperable (Doc 13, Sección 4.3)"}
    E --> F["Informe de restauración<br/>(RTO medido, hallazgos, incidente si falla)"]
```

Verificaciones obligatorias de cada prueba:

1. **(a) Arranque consistente:** la base restaurada arranca, acepta conexiones y pasa las verificaciones de integridad básicas; se mide el RTO real y se compara contra el objetivo (≤ 30 min, Sección 2.1).
2. **(b) Integridad de la cadena de auditoría:** la verificación de la cadena de hashes de `cmp_audit.audit_entries` (Doc 11, Sección 4.3, `AuditChainVerificationJob`) se ejecuta sobre la copia restaurada y debe quedar **en verde**; una cadena rota tras restaurar = incidente crítico (Doc 14, Sección 4.2).
3. **(c) Irrecuperabilidad de PII tras Crypto-Shredding** (Doc 13, Sección 4.3): se seleccionan usuarios con shredding ejecutado y se verifica que su PII en el respaldo restaurado es **criptográficamente irrecuperable** (claves destruidas, no restauradas); la restauración nunca "revive" PII eliminada.
4. **Automatización:** el protocolo se ejecuta como pipeline automatizado (restore → verificaciones → informe); un fallo de cualquier verificación abre incidente (Doc 14, Sección 4.2) y bloquea la purga de respaldos antiguos hasta su resolución.
5. **El protocolo se ensaya también en Staging** tras cada cambio mayor de infraestructura (Sección 20.1).

---

## 4. Observabilidad integral con OpenTelemetry y alertas (Secciones 19.3 y 25.6)

### 4.1. Instrumentación estándar OpenTelemetry (Sección 19.3)

La instrumentación OTel vive en `Cmp.BuildingBlocks.Infrastructure` (Doc 01, Sección 4.2) y es heredada por `Cmp.Api` y `Cmp.Worker` sin configuración por módulo (Sección 19.3: "OpenTelemetry será el estándar de instrumentación"):

| Señal | Implementación | Reglas |
|---|---|---|
| **Métricas** | OTel Metrics API → colector (Prometheus/OTLP) | **RED por endpoint** (Rate, Errors, Duration con histogramas p50/p95/p99); latencia y profundidad de Outbox y Webhooks (Doc 10); métricas de jobs del Worker |
| **Logs** | Logs estructurados **JSON** → backend centralizado | Sanitizados (Doc 11, Sección 3.1): **sin datos `Restringidos` ni PII** (Secciones 14 y 17.1); correlación por `CorrelationId` y `trace_id` |
| **Trazas distribuidas** | OTel Traces con propagación W3C `traceparent` + cabecera `X-Correlation-Id` | Extremo a extremo: Frontend → API → PostgreSQL → Outbox → Worker → Webhooks (Doc 10) |
| **Alertas** | Reglas sobre métricas y señales (Sección 4.3) | Notificación a CMP Admin (Sección 15.1) |
| **Dashboards** | Dashboards por servicio y por negocio | Estado del Worker, Outbox, Dead Letter, cuotas (Sección 15.2) |

Reglas de instrumentación:

1. **Correlación de extremo a extremo** (Sección 19.3: "correlación mediante CorrelationId"): el `CorrelationId` (UUID v7, Doc 09, Sección 6.3) se propaga con W3C `traceparent` + cabecera `X-Correlation-Id` desde el Frontend → API → PostgreSQL (campo en auditoría, Doc 11) → Outbox → Worker → Webhooks; cualquier incidente se reconstruye con una sola consulta.
2. **Logs sanitizados** (Secciones 14 y 17.1): los logs estructurados JSON pasan por el mismo redactor que la auditoría (Doc 11, Sección 3.1); **jamás** contienen datos `Restringidos` (tokens, claves, secretos) ni PII; su presencia es defecto bloqueante (Doc 14, Sección 2.1).
3. **La instrumentación es transversal, no por módulo:** los módulos no configuran OTel; el BuildingBlock lo hace uniforme (Doc 01, Sección 4.2).
4. **Los logs de seguridad se retienen 90 días** (Doc 14, Sección 4.4); los logs operativos generales según su política, con cuotas (Sección 19.5).

### 4.2. Métricas RED y métricas de negocio operativo

Métricas RED por endpoint (Sección 19.3) + métricas de plataforma:

| Métrica | Tipo | Umbral de alerta |
|---|---|---|
| `http.server.request.duration` (p50/p95/p99) por endpoint | Histograma | p99 > 1.5 s (Sección 4.3) |
| `http.server.request.count` / `error.count` (5xx) | Contador | Tasa 5xx > 1 % (Sección 4.3) |
| `outbox.messages.pending` / `oldest_pending_age` | Gauge | Atraso > 5 min (Sección 4.3) |
| `webhook.delivery.duration` / `dead_letter.count` | Histograma / Contador | Dead Letter creciente (Sección 4.3) |
| `worker.job.duration` / `job.failures` por job | Histograma / Contador | Fallos repetidos (Sección 4.3) |
| `storage.quota.usage_ratio` por empresa | Gauge | 80 % / 95 % (Sección 19.5, Doc 12, Sección 4.4) |
| `db.replication.lag` | Gauge | Lag > 30 s (Sección 4.3) |

### 4.3. Alertas operativas críticas (Secciones 19.3 y 25.6)

Umbrales iniciales (Sección 25.6: "umbrales de alertas"); notifican a CMP Admin (Sección 15.1) y, según severidad, abren incidente (Doc 14, Sección 4.2):

| Alerta | Condición (umbral inicial) | Severidad | Acción |
|---|---|---|---|
| Latencia p99 > 1.5 s | 5 min sostenidos | High | Investigación; revisar despliegue reciente |
| Tasa de errores 5xx > 1 % | 5 min sostenidos | High | Investigación; rollback si coincide con despliegue (Sección 2.3) |
| Cola de Outbox atrasada > 5 min | `oldest_pending_age` > 5 min | High | Revisión del Worker; escalado horizontal |
| Dead Letter creciente | > 10 mensajes nuevos/hora | High | Panel de Doc 10, Sección 5.5; reprocesamiento |
| Fallo de verificación de cadena de auditoría | Cualquier rotura | **Critical** | Incidente automático (Doc 14, Sección 4.2); bloqueo de purga (Doc 11) |
| Uso de almacenamiento > 80 % / 95 % | Por empresa (cuotas, Sección 19.5) y global | Medium / High | Alertas de capacidad; jamás eliminación automática de facturas (Sección 19.5) |
| Lag de replicación > 30 s | Standby atrasado | Medium | Revisión de la replicación |
| Health check `/health/ready` fallido | 1 min sostenido | High | Retiro de instancia; reemplazo automático |
| Fallo de prueba trimestral de restauración | Cualquier verificación | **Critical** | Incidente; bloqueo de purga de respaldos (Sección 3.2) |

Reglas de alertas:

1. **Umbrales iniciales configurables** (Sección 25.6); las alertas críticas notifican a CMP Admin por el canal de notificaciones (Sección 5.1) y por el canal de guardia.
2. **Las alertas correlacionan por `CorrelationId`** (Sección 19.3) para saltar del síntoma a la traza completa.
3. **Las alertas de capacidad respetan la Sección 19.5:** las cuotas jamás provocan eliminación automática de facturas originales ni información de conservación permanente (Doc 12, Sección 4.4).

---

## 5. Módulos operativos: `Notifications` y `Administration` / Dashboard (Secciones 15.1 y 15.2)

### 5.1. Motor de notificaciones (`Cmp.Modules.Notifications`) (Sección 15.1)

CMP tendrá notificaciones internas y por correo para CMP Admin (Sección 15.1). El motor distingue dos categorías con reglas opuestas:

| Categoría | Destinatario | Canales | Configuración |
|---|---|---|---|
| **Transaccionales críticas** | `Company Administrators` | Correo electrónico (+ interno) | **Obligatorias y no desactivables** (Sección 15.1) |
| **Operativas** | `CMP Admin` (internos) | Interno + correo | **Configurables por tipo y canal** (Sección 15.1: "la configuración de preferencias por tipo y canal aplicará exclusivamente a las notificaciones operativas de los CMP Admin internos") |

Catálogo de notificaciones:

| Tipo | Categoría | Disparador | Desactivable |
|---|---|---|---|
| Invitación de usuario | Transaccional crítica | Identity (Doc 04): invitación enviada | **No** (Sección 15.1) |
| Factura próxima a vencer | Transaccional crítica | Billing (Doc 08): umbral de días configurable | **No** |
| Factura vencida | Transaccional crítica | Billing (Doc 08) | **No** |
| Suspensión inminente por mora | Transaccional crítica | Billing (Doc 08, Sección 4.2) | **No** |
| Suspensión ejecutada por mora | Transaccional crítica | Billing (Doc 08, Sección 4.3) | **No** |
| Reactivación | Transaccional crítica | Billing (Doc 08, Sección 4.4) | **No** |
| Exceso de cupo de usuarios | Transaccional crítica | Companies (Doc 03, Sección 5.2) | **No** |
| Facturas vencidas (resumen) | Operativa (CMP Admin) | Billing | Configurable por tipo y canal |
| Mora / Suspensión / Reactivación (operativas) | Operativa (CMP Admin) | Billing | Configurable |
| Exceso de usuarios (resumen) | Operativa (CMP Admin) | Companies | Configurable |
| Renovaciones | Operativa (CMP Admin) | Subscriptions (Doc 07) | Configurable |
| Errores de importación | Operativa (CMP Admin) | Módulos correspondientes | Configurable |
| Fallos de distribución de eventos | Operativa (CMP Admin) | Events (Doc 10, Dead Letter) | Configurable |
| Alertas de seguridad e incidentes | Operativa (CMP Admin) | SecurityIncidents (Doc 14, Sección 4.2) | Configurable (canal de guardia siempre activo) |

Reglas del motor:

1. **Transaccionales críticas obligatorias y no desactivables** (Sección 15.1): invitaciones, avisos de facturas próximas a vencer/vencidas, suspensión inminente o ejecutada por mora y exceso de cupo de usuarios llegan **siempre por correo**; ningún ajuste de preferencias puede desactivarlas. **Resolución de destinatarios:** para las notificaciones dirigidas a nivel de empresa (facturas próximas a vencer/vencidas, suspensión inminente o ejecutada por mora, exceso de cupo de usuarios), el motor resuelve y envía el correo a **todos los `Company Administrators` activos** de esa `CompanyId`; las **invitaciones** van al correo del invitado (no a los administradores).
2. **Preferencias solo para operativas de CMP Admin** (Sección 15.1): la configuración por tipo y canal (interno + correo) aplica **exclusivamente** a las notificaciones operativas de los CMP Admin internos; jamás a las transaccionales de Company Administrators.
3. **Las operaciones documentales no generan notificaciones automáticas** (Sección 13.5): ninguna operación de Documents (Doc 12) dispara notificaciones; el módulo Notifications no consume eventos documentales.
4. **Los productos pueden implementar sus propias notificaciones funcionales** (Sección 15.1): fuera del alcance de este motor; los productos consumen los eventos (Doc 10) y notifican por sus propios canales.
5. **Entrega confiable:** el envío usa el patrón Outbox (Doc 10, Sección 4.1) con reintentos y Dead Letter propia; el fallo de envío de una transaccional crítica se reintenta y alerta (no se descarta silenciosamente).
6. **Sin PII en el cuerpo de logs** (Sección 14): los registros de envío referencian por UUID v7; el contenido del correo se genera en el momento del envío.

### 5.2. Dashboard administrativo (`Cmp.Modules.Administration`) (Sección 15.2)

Dashboard integral, comercial y operativo (Sección 15.2), **con la prohibición absoluta de importes, ingresos, saldos o métricas financieras** (Sección 15.2: "no incluirá importes, ingresos, saldos ni métricas financieras"). Vistas agregadas de **solo lectura**:

| Vista | Métricas (contadores enteros, Sección 2.2) | Fuente |
|---|---|---|
| Clientes | Activos y suspendidos | Companies (Doc 03) |
| Facturas | Registradas, pendientes, vencidas (**contadores, jamás importes**) | Billing (Docs 07/08) |
| Suscripciones | Activas, suspendidas, por producto | Subscriptions (Doc 07) |
| Licencias | Activas, suspendidas, por producto | Licenses (Doc 07) |
| Módulos | Activos por producto | Products (Doc 06) |
| Usuarios | Totales, activos, por empresa | Identity (Doc 04) |
| Exceso de usuarios | Empresas sobre cupo | Companies (Doc 03, Sección 5.2) |
| Integraciones | Credenciales M2M activas, productos conectados | Integrations (Doc 09) |
| Distribución de eventos | Entregados, pendientes, Dead Letter | Events (Doc 10) |
| Estado del Worker | Instancias activas, jobs en ejecución, salud | Health checks (Sección 2.3) + OTel (Sección 4) |

Reglas del dashboard:

1. **Prohibición absoluta de importes, ingresos, saldos o métricas financieras** (Sección 15.2): todas las métricas son **contadores enteros** (Sección 2.2 de la constitución: CMP no gestiona importes ni montos monetarios); ninguna vista agrega, calcula ni expone valores monetarios.
2. **Solo lectura:** el dashboard agrega consultas de los módulos vía sus contratos públicos (Doc 01, Sección 4.2); no muta estado de negocio.
3. **Agregación sin PII** (Sección 14): las vistas exponen contadores y estados; los detalles de personas se resuelven en sus módulos (Identity, Privacy).
4. **El dashboard es la vista operativa de CMP Admin** (Sección 15.2: "integral, comercial y operativo"); los datos de salud (Worker, Outbox, Dead Letter, alertas) provienen de la observabilidad (Sección 4).

---

## 6. Contratos públicos, endpoints REST y matriz de pruebas

### 6.1. Contratos públicos `INotificationsApi` e `IAdministrationApi`

```csharp
// Cmp.Modules.Notifications.PublicApi/INotificationsApi.cs
namespace Cmp.Modules.Notifications.PublicApi;

/// <summary>Contrato público en memoria del módulo Notifications (Doc 01, Sección 4.2).
/// Consumido por los módulos que disparan notificaciones transaccionales críticas
/// (Identity, Billing, Companies) y por la operación (alertas, Sección 4.3).</summary>
public interface INotificationsApi
{
    /// <summary>Envía una notificación transaccional crítica (obligatoria y no
    /// desactivable, Sección 15.1). Para notificaciones a nivel de empresa, el motor
    /// resuelve y envía a TODOS los Company Administrators activos de la CompanyId;
    /// las invitaciones van al correo del invitado. La solicitud de envío se persiste
    /// dentro de la transacción de negocio (patrón Outbox, Doc 10, Sección 4.1) y se
    /// entrega con reintentos ante fallos temporales del proveedor SMTP.</summary>
    Task SendTransactionalAsync(TransactionalNotification notification, CancellationToken ct = default);

    /// <summary>Envía una notificación operativa a CMP Admin (respeta preferencias
    /// por tipo y canal, Sección 15.1). La solicitud de envío se persiste dentro de
    /// la transacción de negocio (patrón Outbox) con reintentos ante fallos SMTP.</summary>
    Task SendOperationalAsync(OperationalNotification notification, CancellationToken ct = default);

    /// <summary>Preferencias de notificaciones operativas de un usuario CMP Admin.</summary>
    Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(Guid adminUserId, CancellationToken ct = default);

    /// <summary>Actualiza preferencias por tipo y canal (solo notificaciones operativas).</summary>
    Task UpdatePreferenceAsync(Guid adminUserId, string notificationType, string channel, bool enabled, CancellationToken ct = default);
}

public sealed record TransactionalNotification(
    Guid CompanyId, Guid RecipientUserId, string NotificationType,
    string Subject, string Body, Guid? RelatedEntityId);

public sealed record OperationalNotification(
    string NotificationType, string Channel, string Subject, string Body,
    Guid? CompanyId, Guid? CorrelationId);

public sealed record NotificationPreferenceDto(
    Guid AdminUserId, string NotificationType, string Channel, bool Enabled);
```

```csharp
// Cmp.Modules.Administration.PublicApi/IAdministrationApi.cs
namespace Cmp.Modules.Administration.PublicApi;

/// <summary>Contrato público en memoria del dashboard administrativo (Doc 01, Sección 4.2).
/// Vistas agregadas de solo lectura (Sección 15.2), sin importes ni métricas financieras.</summary>
public interface IAdministrationApi
{
    /// <summary>Resumen operativo global para el dashboard (contadores enteros, jamás importes).</summary>
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default);

    /// <summary>Distribución de eventos: entregados, pendientes, Dead Letter (Doc 10).</summary>
    Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default);

    /// <summary>Estado de salud del Worker y sus jobs (Sección 2.3 + Sección 4).</summary>
    Task<WorkerHealthDto> GetWorkerHealthAsync(CancellationToken ct = default);
}

public sealed record DashboardSummaryDto(
    int ActiveCompanies, int SuspendedCompanies,
    int RegisteredInvoices, int PendingInvoices, int OverdueInvoices,
    int ActiveSubscriptions, int ActiveLicenses, int ActiveModules,
    int TotalUsers, int CompaniesOverUserQuota,
    int ActiveIntegrations, int EventsDelivered, int EventsPending, int DeadLetterCount);

public sealed record EventDistributionSummaryDto(
    int DeliveredLast24h, int Pending, int DeadLetter, double AverageDeliverySeconds);

public sealed record WorkerHealthDto(
    int ActiveInstances, int RunningJobs, bool IsHealthy, DateTimeOffset LastHeartbeatUtc);
```

Consumidores:

| Consumidor | Uso |
|---|---|
| `Identity`, `Billing`, `Companies`, `Subscriptions` | Disparan notificaciones transaccionales críticas vía `INotificationsApi` (Sección 15.1) |
| `SecurityIncidents` (Doc 14), `Events` (Doc 10) | Notificaciones operativas de alertas y Dead Letter (Sección 15.1) |
| Frontend administrativo (Doc 16) | Consume `IAdministrationApi` para el dashboard (Sección 15.2) |

Reglas de los contratos:

1. **`SendTransactionalAsync` ignora preferencias** (Sección 15.1): las transaccionales críticas no consultan ni respetan configuración de desactivación; para notificaciones a nivel de empresa resuelve **todos los `Company Administrators` activos** de la `CompanyId` (las invitaciones van al correo del invitado).
2. **Encolado transaccional (patrón Outbox):** `SendTransactionalAsync` y `SendOperationalAsync` **persisten la solicitud de envío dentro de la transacción de negocio** (patrón Outbox, Doc 10, Sección 4.1): si la transacción de negocio se confirma, la notificación se entrega con reintentos ante fallos temporales del proveedor SMTP; si la transacción se revierte, la notificación jamás se envía. El envío real es asíncrono (Worker) con reintentos y Dead Letter propia.
3. **`IAdministrationApi` solo expone contadores enteros** (Sección 15.2): ningún DTO contiene campos monetarios; verificado por pruebas de arquitectura (Sección 6.4, U9).
4. **Verificación de arquitectura:** ningún módulo referencia las tablas de `cmp_notifications` o `cmp_administration` directamente (Doc 01, Sección 4.5).

### 6.2. Endpoints REST

Expuestos mediante `MapNotificationsEndpoints` y `MapAdministrationEndpoints` en `Cmp.Modules.*.Infrastructure` (Doc 01, Sección 4.1).

| Método | Ruta | Actor | Éxito | Errores |
|---|---|---|---|---|
| `GET` | `/api/v1/notifications/preferences` | CMP Admin | `200` preferencias operativas propias | `403` |
| `PUT` | `/api/v1/notifications/preferences` | CMP Admin | `200` preferencias actualizadas (solo operativas) | `400` (tipo transaccional), `403` |
| `GET` | `/api/v1/notifications/history` | CMP Admin | `200` historial de notificaciones enviadas | `403` |
| `GET` | `/api/v1/administration/dashboard` | CMP Admin | `200` resumen integral (contadores) | `403` |
| `GET` | `/api/v1/administration/events-distribution` | CMP Admin | `200` distribución de eventos | `403` |
| `GET` | `/api/v1/administration/worker-health` | CMP Admin | `200` estado del Worker | `403` |
| `GET` | `/health/live` | Balanceador / orquestador | `200` proceso vivo | `503` |
| `GET` | `/health/ready` | Balanceador / orquestador | `200` dependencias OK (PostgreSQL, Object Storage, Secret Manager) | `503` |

Notas:

- **Las preferencias jamás afectan transaccionales críticas** (Sección 15.1): un intento de desactivar un tipo transaccional responde `400` y queda auditado.
- **El dashboard es de solo lectura** (Sección 15.2): ningún endpoint de `Administration` muta estado de negocio.
- **Ningún endpoint del dashboard expone importes** (Sección 15.2): verificado por pruebas de arquitectura y de integración (Sección 6.4).
- **Los endpoints de salud no requieren autenticación** (uso interno del balanceador/orquestador); `/health/ready` no expone detalles de infraestructura.

### 6.3. Matriz de pruebas

**Pruebas unitarias (dominio y aplicación):**

| # | Escenario | Resultado esperado |
|---|---|---|
| U1 | Notificación transaccional crítica | Se envía siempre por correo al Company Administrator; ignorada cualquier preferencia (Sección 15.1) |
| U2 | Preferencia no desactiva transaccional | `UpdatePreference` sobre tipo transaccional → rechazado (`400`) |
| U3 | Preferencia operativa configurable | CMP Admin desactiva "fallos de distribución de eventos" por canal interno; el correo sigue según configuración |
| U4 | Operaciones documentales sin notificaciones | Ningún evento documental (Doc 12) dispara notificación (Sección 13.5) |
| U5 | Dashboard sin importes | Ningún DTO del dashboard contiene campos monetarios (prueba de arquitectura) |
| U6 | Contadores enteros | Facturas "vencidas" = contador, jamás suma de importes (Sección 15.2) |
| U7 | RPO/RTO declarados | Objetivos 99.9 % / RPO ≤ 5 min / RTO ≤ 30 min documentados y medibles (Sección 2.1) |
| U8 | Logs sanitizados | Payload con token/PII → redactado (Doc 11, Sección 3.1) |
| U9 | Correlación de extremo a extremo | `CorrelationId` presente en API, auditoría, Outbox, Worker y webhook (Doc 09, Sección 6.3) |
| U10 | Umbrales de alerta configurables | Cambio de umbral sin despliegue (configuración) |

**Pruebas de integración (Testcontainers + entorno de despliegue simulado):**

| # | Escenario | Resultado esperado |
|---|---|---|
| I1 | Failover automático de PostgreSQL | Primary caído → standby asciende ≤ 1 min; API reconecta vía PgBouncer sin intervención |
| I2 | RPO ≤ 5 min con PITR | Restauración a punto de 5 min atrás; pérdida máxima = WAL no archivado |
| I3 | RTO ≤ 30 min | Restauración completa desde backup + WAL en entorno aislado ≤ 30 min |
| I4 | Reemplazo automático de instancia API | Health check fallido → instancia reemplazada; tráfico redistribuido |
| I5 | Worker coordinado sin duplicación | 2+ instancias de Worker con `FOR UPDATE SKIP LOCKED` (Doc 10) y advisory locks (Doc 11): sin trabajo duplicado ni perdido |
| I6 | Health checks `/health/live` y `/health/ready` | Ready verifica PostgreSQL, Object Storage y Secret Manager; fallo → instancia fuera del pool |
| I7 | Rollback automático ante fallo de health checks | Despliegue con instancias fallidas → reversión automática a la versión anterior (Sección 20.2) |
| I8 | Despliegue gradual | Rolling deployment; nueva instancia recibe tráfico solo tras pasar `/health/ready` |
| I9 | PITR cada ≤ 5 minutos | WAL archivado continuamente; RPO ≤ 5 min verificado |
| I10 | Retención de respaldos | Purga vencida: 7 días PITR / 30 días diario / 12 semanas semanal; purga auditada |
| I11 | Respaldos cifrados y cross-account | Bucket inmutable en cuenta separada; borrado desde producción denegado |
| I12 | Prueba trimestral: arranque consistente | Restauración automatizada arranca y pasa verificaciones básicas |
| I13 | Prueba trimestral: cadena de auditoría en verde | `cmp_audit.audit_entries` restaurado → verificación de cadena (Doc 11, Sección 4.3) en verde |
| I14 | Prueba trimestral: PII shredded irrecuperable | Usuario con Crypto-Shredding (Doc 13, Sección 4.3) → PII irrecuperable en el respaldo restaurado |
| I15 | Correlación extremo a extremo | `traceparent` + `X-Correlation-Id` propagados Frontend → API → PostgreSQL → Outbox → Worker → Webhooks |
| I16 | Logs sin datos restringidos ni PII | Barrido de logs: ningún token/clave/PII en claro (Secciones 14 y 17.1) |
| I17 | Métricas RED por endpoint | Rate, Errors, Duration exportadas por endpoint con histogramas p50/p95/p99 |
| I18 | Alerta de Outbox atrasada | `oldest_pending_age` > 5 min → alerta High disparada |
| I19 | Alerta de cadena de auditoría | Rotura simulada → alerta Critical + incidente automático (Doc 14) |
| I20 | Alertas de cuota 80 %/95 % | Uso de almacenamiento supera umbral → alerta; sin eliminación automática de facturas (Sección 19.5) |
| I21 | Transaccional crítica no desactivable | Preferencia desactivada → la notificación se envía igualmente (Sección 15.1) |
| I22 | Preferencias solo para operativas | Configuración por tipo y canal efectiva solo en notificaciones operativas de CMP Admin |
| I23 | Dashboard solo lectura | Ningún endpoint de Administration muta estado de negocio |
| I24 | Estado del Worker en dashboard | Instancias activas, jobs y salud visibles desde health checks + OTel |
| I25 | Sin notificaciones documentales | Operación documental (Doc 12) → cero notificaciones generadas (Sección 13.5) |
| I26 | Entrega confiable de transaccional crítica | Fallo de envío → reintento con Outbox; jamás descartada silenciosamente |

**Criterios de aceptación generales:**

- Las pruebas de failover automático (I1), PITR/RPO (I2), restauración con cadena en verde (I13), irrecuperabilidad de PII (I14) y transaccionales no desactivables (I21) son **bloqueantes en CI/CD** (Sección 22.3).
- Ningún log contiene datos `Restringidos` ni PII (Secciones 14 y 17.1); verificado en CI y en runtime.
- Ninguna vista del dashboard expone importes, ingresos, saldos ni métricas financieras (Sección 15.2); verificado por pruebas de arquitectura.
- Las cuotas y alertas de capacidad jamás provocan eliminación automática de facturas originales (Sección 19.5).

---

## 7. Trazabilidad con constitution.md v0.2.1

| Requisito de la constitución | Cobertura en este documento |
|---|---|
| 15.1 Notificaciones internas y por correo para CMP Admin; transaccionales críticas obligatorias y no desactivables; preferencias solo para operativas | Sección 5.1 |
| 15.2 Dashboard sin importes/ingresos/saldos; métricas de la lista | Sección 5.2 |
| 19.1 Alta disponibilidad; API redundante; PostgreSQL HA; Worker recuperable; balanceo; health checks; failover; sin distribución geográfica inicial | Sección 2.2 |
| 19.2 Respaldos frecuentes/diarios/semanales; retención configurable; PITR; pruebas periódicas; cifrado; fuera del servidor principal | Sección 3 |
| 19.3 OpenTelemetry: métricas, logs, trazas, alertas, dashboards, CorrelationId | Sección 4 |
| 19.4 Reintentos, Dead Letter, panel, reprocesamiento, idempotencia | Secciones 4.2, 4.3 (referencia Doc 10) |
| 19.5 Cuotas con alertas; jamás eliminación automática de facturas | Secciones 4.3, 5.2 |
| 20.1 Tres entornos independientes; validación en Staging obligatoria | Secciones 2.3, 3.2 |
| 20.2 Despliegue gradual, health checks, rollback automático, migraciones compatibles | Sección 2.3 |
| 25.6 Disponibilidad, RPO/RTO, frecuencia y retención de respaldos, umbrales de alertas | Secciones 2.1, 3.1, 4.3 |
| 13.5 Sin notificaciones automáticas en operaciones documentales | Sección 5.1 |
| 14 / 17.1 Sin PII ni datos Restringidos en logs | Sección 4.1 |
| 23.5 UTC estricto | Secciones 2, 4 |
| 24.1 UUID v7 (`CorrelationId`) | Sección 4.1 |

**Criterio de avance:** este documento ha sido revisado y **aprobado**. Su aprobación habilita el inicio del Punto 16 de la Sección 26 (Frontend administrativo), desarrollado en el Documento 16.

---

**Fin de la Especificación de Arquitectura N.º 15 — CMP v0.2.1**



