# Changelog de Contratos OpenAPI — CMP

Formato basado en [Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/).
Cada PR que toca contratos actualiza este archivo (Doc 01 §6.1). Los cambios
incompatibles exigen nueva versión (`/api/v2/`, Doc 09 §6.2).

## [1.0.0] — 2026-12-07

### Added (línea base)

- Especificación raíz OpenAPI 3.1.0 de `/api/v1/` (`cmp-api.v1.yaml`).
- Metadatos, servidores y etiquetas por dominio (`Health`, `Auth`).
- Esquemas de seguridad del modelo dual (Doc 09 §4):
  - `BearerAuth` — JWT contextual de usuario humano (Modo 1).
  - `M2mBasicAuth` — `client_id:client_secret` vía Basic (Modo 2).
  - `M2mBearerAuth` — token M2M opaco de 10 min (Modo 2).
  - `UserContextHeader` — `X-CMP-User-Context: Bearer <jwt_contextual>` (Modo 3 dual).
- Estándar de errores RFC 9457: `ProblemDetails` con `correlationId` obligatorio
  y `code` estable; cabecera `X-Correlation-Id` en toda respuesta (Doc 09 §6.3).
- Endpoints de salud: `GET /health/live`, `GET /health/ready`.
- Endpoints de identidad base (Doc 04 §4): `POST /api/v1/auth/login`,
  `/select-context`, `/switch-context`, `/refresh`, `/logout`.

### Reglas de gobernanza

- Contrato primero: el código se ajusta al contrato, no al revés (constitution §21.4).
- Solo cambios aditivos dentro de `v1`; renombrar/eliminar campos, hacer obligatorio
  un campo opcional o cambiar tipos/semántica de errores exige `v2`.
- Validación de estructura OpenAPI y JSON Schema en `Cmp.ContractTests`; `scripts/validate-contracts.sh`
  ejecuta la suite y Spectral cuando está instalado en el runner.
- La línea base `v1.0.0` no tiene una versión anterior para comparar con `oasdiff`;
  la compatibilidad de cambios posteriores se comprobará contra la última versión publicada
  cuando se configure `OASDIFF_BASE_SPEC` y esté instalado `oasdiff`.

## [1.1.0] — 2026-12-07 (W1-T1)

### Añadido
- Endpoints del módulo Companies (Doc 03 §5.1):
  - `POST /api/v1/companies` — registro (CMP Admin), 201 + Location; 409 por TaxIdentification duplicada.
  - `GET /api/v1/companies` — listado paginado global (CMP Admin, bypass auditado).
  - `GET /api/v1/companies/{id}` — 404 anti-enumeración fuera de contexto.
  - `PUT /api/v1/companies/{id}` — actualización de perfil (prohibida en Deactivated).
  - `POST /api/v1/companies/{id}/deactivate` — baja lógica con motivo obligatorio.
  - `POST /api/v1/companies/{id}/administrative-reactivation` — reactivación excepcional auditada.
- Esquemas: `RegisterCompanyRequest`, `UpdateCompanyRequest`, `CompanyResponse`, `DeactivateCompanyRequest`, `AdministrativeReactivationRequest`.
- Nota normativa: `SuspendCompanyForDelinquency` y `ReactivateFromDelinquency` NO tienen endpoint HTTP (solo Worker, Doc 03 §5.1).
