# ADR-0002: Aislamiento multi-tenant con PostgreSQL RLS

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura, Seguridad y responsable de datos
- **Secciones de constitution.md afectadas:** 4.1, 4.2, 17.4

## Contexto
Los datos de varias empresas comparten una plataforma y no deben filtrarse entre tenants, incluso ante errores de consulta en la aplicación. Mantener una base de datos por empresa duplicaría la operación y fragmentaría la identidad global, auditoría y outbox.

## Decisión
Se utilizará una base PostgreSQL compartida, con esquemas delimitados por módulo. Las tablas tenant-scoped llevarán `company_id` no nulo; la aplicación establecerá el contexto autenticado y PostgreSQL aplicará Row-Level Security con políticas habilitadas y forzadas. El contexto se inyectará dentro de la transacción y no se confiará en un `CompanyId` libre del cliente.

## Consecuencias
- El filtro de aplicación y RLS proporcionan capas complementarias de aislamiento.
- Consultas, jobs y migraciones deben operar con roles y contextos explícitos; las pruebas deben verificar el aislamiento con PostgreSQL real.
- RLS no sustituye la autorización ni permite exponer identificadores de otro tenant.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §4.1 y §4.2, además de las obligaciones de protección de API de §17.4.
