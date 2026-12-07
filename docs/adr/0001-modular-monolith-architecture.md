# ADR-0001: Monolito modular con procesos independientes

- **Estado:** Aceptada
- **Fecha:** 2026-12-07
- **Decisores:** Propietario del producto, Arquitectura y responsables de plataforma
- **Secciones de constitution.md afectadas:** 3.1, 3.3, 3.4, 21.1

## Contexto
CMP requiere consistencia transaccional entre módulos, fronteras explícitas de dominio y despliegue operable por un equipo de plataforma. Empezar como microservicios multiplicaría despliegues y coordinación antes de que exista una necesidad demostrada de escalar componentes por separado.

## Decisión
CMP se implementará como monolito modular en un monorepo. Cada módulo mantendrá proyectos y esquemas de datos delimitados, y expondrá sus capacidades mediante `PublicApi` o eventos de integración. No se permitirán referencias cruzadas entre `Domain` o `Infrastructure` de módulos. La API y el Worker podrán ejecutarse como procesos independientes sobre los mismos contratos y límites modulares.

## Consecuencias
- Se simplifican transacciones, despliegues iniciales y pruebas de integración.
- Los límites modulares deben reforzarse con pruebas de arquitectura para evitar acoplamiento accidental.
- Una separación futura en servicios requerirá conservar contratos y límites, y justificar los costes operativos.

## Cumplimiento normativo
Implementa constitution.md v0.2.1 §3.1, §3.3 y §3.4; las reglas de dependencias del monorepo se verifican según §21.1.
