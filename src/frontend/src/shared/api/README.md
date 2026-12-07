# shared/api — Cliente HTTP tipado

**Prohibido escribir archivos de API a mano.** Todo el cliente se genera desde
`contracts/openapi/v1/cmp-api.v1.yaml` con `npm run generate:api` (openapi-typescript).
El workflow `frontend-ci` verifica que los archivos generados estén sincronizados.

- `schema.d.ts` — tipos generados (no editar).
- `client.ts` — instancia de fetch tipada con manejo de ProblemDetails RFC 9457.
