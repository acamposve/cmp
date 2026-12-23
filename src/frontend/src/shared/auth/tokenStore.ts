/**
 * Almacén de tokens estrictamente en memoria (Doc 16 §3.1, constitution §17.4).
 *
 * REGLA ABSOLUTA: el Access Token contextual (y cualquier material de sesión
 * sensible) vive SOLO en una variable de módulo. Jamás en localStorage,
 * sessionStorage ni cookies accesibles por JavaScript. Un XSS no puede
 * extraerlo; al recargar la página la sesión se renueva silenciosamente.
 */

/**
 * Estado de sesión en memoria. `accessToken` es el JWT contextual (5-15 min)
 * con company_id, membership_id y roles (Doc 04 §4.1).
 */
export interface SessionTokens {
  accessToken: string;
  /** Expiración del access token en UTC (ISO 8601, del campo expiresAtUtc). */
  expiresAtUtc: string;
}

let currentTokens: SessionTokens | null = null;

/** Lectura del token en memoria (jamás persistido). */
export function getAccessToken(): string | null {
  return currentTokens?.accessToken ?? null;
}

/** Lectura de la expiración en UTC (ISO 8601) o null si no hay sesión. */
export function getExpiresAtUtc(): string | null {
  return currentTokens?.expiresAtUtc ?? null;
}

/** Reemplaza el token en memoria (login, refresh o cambio de contexto). */
export function setTokens(tokens: SessionTokens): void {
  currentTokens = { ...tokens };
}

/** Indica si hay un access token en memoria. */
export function hasAccessToken(): boolean {
  return currentTokens !== null;
}

/** Limpieza total del estado en memoria (logout o expiración de sesión). */
export function clearTokens(): void {
  currentTokens = null;
}

/**
 * Indica si el token está próximo a expirar (margen de 30 segundos) o ya expiró.
 * Usado por el interceptor para refrescar preventivamente.
 */
export function isExpiringSoon(nowUtc: Date = new Date()): boolean {
  if (currentTokens === null) {
    return false;
  }
  const expires = new Date(currentTokens.expiresAtUtc).getTime();
  return expires - nowUtc.getTime() <= 30_000;
}
