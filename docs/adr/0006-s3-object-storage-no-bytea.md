# ADR-0006: Object Storage compatible con S3; sin BYTEA

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura, Documents y Operaciones
- **Secciones de constitution.md afectadas:** 3.2, 13.1, 13.2, 19.5

## Contexto
Los documentos requieren límites de tamaño, validación de contenido, integridad y acceso controlado. Guardar los binarios en PostgreSQL aumenta el tamaño de respaldos y acopla el ciclo de vida de documentos a la base de datos.

## Decisión
El contenido binario se guardará en almacenamiento de objetos compatible con S3, detrás de la abstracción `DocumentStorage`. PostgreSQL almacenará únicamente metadatos y el hash de integridad; no se utilizará `BYTEA` para contenido documental.

## Consecuencias
- Los documentos pueden escalar y conservarse independientemente de las tablas relacionales.
- La consistencia entre metadatos y objeto requiere reconciliación y manejo explícito de fallos parciales.
- Las claves de almacenamiento y operaciones de lectura deben respetar el tenant y las políticas de acceso.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §3.2, §13.1, §13.2 y §19.5.
