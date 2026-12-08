# ADR-0008: Leases de licencia firmados y tolerancia offline limitada

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Producto, Licenses, Seguridad y Arquitectura
- **Secciones de constitution.md afectadas:** 8.2, 11.7, 11.8, 19.1

## Contexto
Los productos satélite necesitan validar permisos durante interrupciones temporales de CMP, sin convertir la desconexión en acceso indefinido ni impedir la revocación de licencias o sesiones.

## Decisión
CMP emitirá leases de licencia firmados y verificables localmente, con una tolerancia offline máxima de 72 horas. La expiración efectiva no excederá la cobertura de la licencia. Las revocaciones prioritarias se distribuirán por el canal de revocación definido y los productos no extenderán localmente un lease vencido.

## Consecuencias
- Los productos pueden seguir operando ante caídas transitorias, limitando la ventana de desactualización.
- La revocación puede no ser instantánea mientras un producto permanezca desconectado; 72 horas es un riesgo aceptado y acotado.
- La firma, expiración, versión y estado del lease deben validarse antes de habilitar capacidades.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §8.2, §11.7 y §11.8, junto con los requisitos de continuidad de §19.1.
