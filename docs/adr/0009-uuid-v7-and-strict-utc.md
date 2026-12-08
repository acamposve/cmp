# ADR-0009: UUID v7 y timestamps estrictamente UTC

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura, Datos y Operaciones
- **Secciones de constitution.md afectadas:** 23.5, 24.1, 24.2

## Contexto
Los identificadores deben ser únicos y ordenables para persistencia, correlación e idempotencia. Los timestamps en distintas zonas u offsets dificultan ordenar eventos y ejecutar reglas temporales de forma consistente.

## Decisión
Los identificadores internos y públicos se generarán como UUID v7 en la aplicación y nunca se reutilizarán. Los timestamps técnicos y de eventos se persistirán en PostgreSQL como `timestamptz` en UTC; la conversión a la zona horaria comercial se limitará a las reglas de negocio y presentación.

## Consecuencias
- Los UUID v7 facilitan ordenamiento temporal e indexación sin reemplazar autorización.
- Los clientes y productores deben normalizar fechas a UTC antes de persistirlas o publicarlas.
- Las reglas comerciales deben convertir desde UTC a la zona oficial solo donde corresponda, evitando mezclar horario local con instantes persistidos.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §23.5 y §24.1; la evolución de contratos sigue la política de compatibilidad de §24.2.
