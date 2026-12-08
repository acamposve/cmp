# ADR-0004: Transactional Outbox y Worker independiente

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura, Events y Operaciones
- **Secciones de constitution.md afectadas:** 11.4, 11.5, 19.1, 19.4

## Contexto
Los cambios de negocio deben producir eventos sin perder la relación atómica entre la persistencia y su publicación. Una publicación directa desde el request puede perderse tras confirmar la transacción, o duplicarse ante reintentos.

## Decisión
Los eventos de integración se escribirán en una tabla PostgreSQL Outbox dentro de la misma transacción del cambio de negocio. Un Worker independiente reclamará mensajes pendientes de forma concurrente, aplicará reintentos finitos y publicará de forma idempotente conforme a los contratos versionados. La infraestructura de transporte podrá evolucionar sin cambiar esos contratos.

## Consecuencias
- La persistencia del hecho de negocio y la intención de publicación son atómicas.
- Los consumidores deben tolerar duplicados mediante `eventId` y la entrega no equivale a procesamiento exactamente una vez.
- El Worker y la Outbox requieren monitoreo de antigüedad, fallos y dead letters.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §11.4 y §11.5; la disponibilidad y gestión de errores siguen §19.1 y §19.4.
