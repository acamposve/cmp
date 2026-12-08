# ADR-0007: Exclusión de datos monetarios y fiscales

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Producto, Arquitectura y Cumplimiento
- **Secciones de constitution.md afectadas:** 2.2, 9.1, 9.2, 9.3

## Contexto
CMP administra acceso, suscripciones y cobertura de licencias, no contabilidad ni facturación fiscal. El cálculo o almacenamiento de importes, impuestos, saldos o medios de pago ampliaría el alcance regulatorio y duplicaría responsabilidades de sistemas externos.

## Decisión
CMP no calculará, almacenará ni expondrá importes monetarios, monedas, impuestos, saldos ni métodos de pago. Las facturas externas se representarán solo mediante metadatos no monetarios necesarios para asociarlas a una empresa y determinar estados de cobertura o pago.

## Consecuencias
- La responsabilidad monetaria y fiscal permanece en proveedores y sistemas externos.
- Los modelos y contratos deben rechazar campos monetarios no autorizados y evitar inferir importes a partir de metadatos.
- El estado de una factura podrá respaldar reglas de acceso, pero no sustituirá el sistema financiero de origen.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §2.2 y §9.1–§9.3. La prohibición es transversal a persistencia, API, eventos, auditoría y presentación.
