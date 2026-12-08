# ADR-0003: Identidad global y tokens contextuales

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura, Identity y Seguridad
- **Secciones de constitution.md afectadas:** 6.1, 6.2, 6.3, 6.6, 11.2

## Contexto
Una persona puede pertenecer a varias empresas, pero la autorización y el aislamiento de cada operación deben quedar ligados a un contexto inequívoco. Las integraciones M2M también deben poder actuar en nombre de una persona sin perder la identidad de ninguna de las dos partes.

## Decisión
Se mantendrá un `UserId` global y membresías por empresa. La autenticación establecerá una sesión base global; al seleccionar un contexto se emitirá un JWT contextual de corta duración (5–15 minutos) con la identidad y membresía pertinentes. El Refresh Token será global y revocable. Cuando una operación sea dual, se validarán y auditarán simultáneamente las credenciales M2M y el JWT de usuario contextual.

## Consecuencias
- El mismo usuario conserva identidad y factores de autenticación al cambiar de empresa.
- Los cambios de contexto requieren emisión de un nuevo token y una comprobación de membresía y permisos.
- La validación dual añade requisitos de middleware y auditoría; no se aceptará un contexto de empresa enviado sin vínculo con las credenciales autenticadas.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §6.1–§6.3 y §6.6. La autenticación M2M se rige además por §11.2.
