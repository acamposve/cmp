# Central Management Platform (CMP)

Plataforma centralizada de administración comercial, identidad y licenciamiento de productos SaaS de Presencia Virtual.

**Base normativa:** [`constitution.md`](constitution.md) v0.2.1 · **Arquitectura:** [`docs/architecture/`](docs/architecture) · **Plan:** [`docs/implementation/00-implementation-playbook.md`](docs/implementation/00-implementation-playbook.md)

## Estructura del monorepo

| Carpeta | Contenido |
|---|---|
| `src/frontend/` | SPA React + TypeScript (portal administrativo) |
| `src/buildingblocks/` | Paquetes compartidos sin lógica de negocio (`Domain`, `Application`, `Infrastructure`, `Contracts`, `EventContracts`) |
| `src/modules/` | 16 módulos del monolito modular, cada uno con `Domain`, `Application`, `Infrastructure` y `PublicApi` |
| `src/api/` | Host `Cmp.Api` (.NET 10 Web API, solo composición) |
| `src/worker/` | Host `Cmp.Worker` (.NET 10 Background Worker, solo composición) |
| `tests/` | `Cmp.ArchitectureTests`, pruebas por módulo, `Cmp.IntegrationTests` (Testcontainers), `Cmp.ContractTests` |
| `contracts/` | OpenAPI y JSON Schema (fuente de verdad, contract-first) |
| `docs/` | Arquitectura (01–17), ADRs, dominio, despliegue, runbooks |
| `deploy/` | Compose local, Staging, Producción, migraciones |
| `scripts/` | Generación de clientes, validación de contratos, verificación de auditoría |

## Reglas de oro (resumen)

1. Cero campos monetarios. 2. Cero `BYTEA` en PostgreSQL. 3. Aislamiento multi-tenant estricto (`company_id` + RLS). 4. Fronteras del modular monolith vía `PublicApi`/Outbox. 5. Auditoría inmutable sin PII. 6. Crypto-shredding para PII. 7. UUID v7 + `timestamptz` UTC. 8. Tokens solo en memoria en frontend. 9. Contract-first. 10. Cobertura ≥ 80 % en `Domain`/`Application`.

## Desarrollo local

```bash
dotnet build CMP.sln
docker compose -f deploy/compose/docker-compose.yml up -d   # W0-T6
```
