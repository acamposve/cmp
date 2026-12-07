# ADR-0005: Crypto-Shredding y auditoría inmutable

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Seguridad, Privacidad y Arquitectura
- **Secciones de constitution.md afectadas:** 14, 16, 17.3

## Contexto
La auditoría debe permanecer íntegra y verificable, mientras que los datos personales deben poder eliminarse o anonimizarse sin conservar copias legibles en el historial. Guardar PII directa en eventos o auditoría impediría ambos objetivos.

## Decisión
La auditoría será append-only y encadenará hashes criptográficos. Los registros y eventos referenciarán personas mediante identificadores técnicos, no PII directa. La PII necesaria se cifrará con claves desacopladas por usuario bajo gestión segura; ante una solicitud de borrado aprobada se destruirá la clave individual (crypto-shredding), sin modificar la cadena de auditoría.

## Consecuencias
- La integridad histórica puede verificarse sin revelar información personal.
- La pérdida o destrucción de una clave vuelve irrecuperable la PII asociada; el flujo debe autenticar y auditar esa operación.
- Los sanitizadores y validaciones de contratos deben fallar de forma cerrada ante PII no permitida.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §14, §16 y §17.3. Los registros de auditoría no se actualizarán ni eliminarán para ejecutar solicitudes de privacidad.
