/**
 * Cliente HTTP del frontend CMP (Doc 16 §2.1, §3.1 y §3.4).
 *
 * - Los tipos provienen del cliente OpenAPI generado (schema.d.ts); este módulo
 *   es el transporte compartido que inyecta Authorization, X-Correlation-Id y
 *   las defensas CSRF del flujo de refresh (Doc 16 §3.1 regla 4).
 * - Access Token SOLO en memoria (tokenStore); jamás Web Storage.
 * - 401 → renovación silenciosa con un solo intento concurrente (cola);
 *   si falla, la sesión se cierra y se redirige al login.
 */
import { describeApiError, ApiError, type ProblemDetails } from './problemDetails';
import { generateCorrelationId } from './correlationId';
import { decodeJwtPayload } from './jwt';
import { clearSessionMetadata, readSessionMetadata } from './sessionMetadata';
import {
  clearTokens,
  getAccessToken,
  isExpiringSoon,
  setTokens,
  type SessionTokens
} from './tokenStore';

/** Endpoints de sesión protegidos con defensa CSRF adicional (Doc 16 §3.1 regla 4). */
const CSRF_PROTECTED_PATHS = new Set([
  '/api/v1/auth/refresh',
  '/api/v1/auth/switch-context',
  '/api/v1/auth/select-context',
  '/api/v1/auth/logout'
]);

/**
 * Endpoints de credenciales: un 401 significa "credencial o código inválido",
 * no "token expirado"; jamás disparan renovación silenciosa ni cierre de sesión.
 */
const CREDENTIAL_PATHS = new Set([
  '/api/v1/auth/login',
  '/api/v1/auth/refresh',
  '/api/v1/auth/mfa/verify',
  '/api/v1/auth/mfa/enroll'
]);

/** Cabecera anti-CSRF: un formulario HTML cross-site no puede añadirla sin CORS. */
const CSRF_HEADER = 'X-Requested-With';

/** Valor de la cabecera anti-CSRF (identifica peticiones XHR legítimas de la SPA). */
const CSRF_HEADER_VALUE = 'CMP-SPA';

/** Callback invocado cuando la sesión no puede renovarse (logout forzado). */
export type OnSessionExpired = () => void;

interface AuthClientOptions {
  /** Base del API (p. ej. "" con proxy de Vite o "https://api.cmp.example"). */
  baseUrl?: string;
  /** Invocado al expirar la sesión sin posibilidad de renovación. */
  onSessionExpired?: OnSessionExpired;
  /** Fetch alternativo para pruebas. */
  fetchImpl?: typeof fetch;
}

/** Resultado de una petición ya deserializada. */
export interface ApiResult<T> {
  data: T;
  correlationId: string;
}

/**
 * Cliente de sesión del frontend. Encapsula el flujo completo:
 * Authorization Bearer, correlación, refresh silencioso single-flight y
 * parseo de errores RFC 9457.
 */
export class AuthClient {
  private readonly baseUrl: string;
  private readonly onSessionExpired: OnSessionExpired | null;
  private readonly fetchImpl: typeof fetch;
  private refreshPromise: Promise<boolean> | null = null;

  constructor(options: AuthClientOptions = {}) {
    this.baseUrl = options.baseUrl ?? '';
    this.onSessionExpired = options.onSessionExpired ?? null;
    this.fetchImpl = options.fetchImpl ?? fetch.bind(globalThis);
  }

  /**
   * Petición JSON autenticada. Inyecta Authorization y X-Correlation-Id;
   * ante 401 intenta una renovación silenciosa (single-flight) y reintenta
   * una única vez.
   */
  async request<T>(
    method: string,
    path: string,
    body?: unknown,
    correlationId: string = generateCorrelationId()
  ): Promise<ApiResult<T>> {
    const response = await this.sendWithAuth(method, path, body, correlationId);

    if (response.status === 401 && this.canRefresh(path)) {
      const refreshed = await this.refreshSilently();
      if (refreshed) {
        const retry = await this.sendWithAuth(method, path, body, correlationId);
        if (!retry.ok) {
          throw await this.toApiError(retry, correlationId);
        }
        return await this.parseOk(retry, correlationId);
      }
    }

    if (!response.ok) {
      throw await this.toApiError(response, correlationId);
    }
    return await this.parseOk(response, correlationId);
  }

  /** GET conveniente. */
  async get<T>(path: string, correlationId?: string): Promise<ApiResult<T>> {
    return this.request<T>('GET', path, undefined, correlationId);
  }

  /** POST conveniente. */
  async post<T>(path: string, body?: unknown, correlationId?: string): Promise<ApiResult<T>> {
    return this.request<T>('POST', path, body, correlationId);
  }

  /**
   * POST con un token de propósito único (p. ej. mfa_enrollment, Doc 04 §3.1)
   * que jamás se guarda como token de sesión.
   */
  async postWithToken<T>(path: string, token: string, body: unknown): Promise<ApiResult<T>> {
    const correlationId = generateCorrelationId();
    const response = await this.fetchImpl(`${this.baseUrl}${path}`, {
      method: 'POST',
      credentials: 'include',
      headers: { ...this.authHeaders(token, correlationId, false), 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    });
    if (!response.ok) {
      throw await this.toApiError(response, correlationId);
    }
    return this.parseOk(response, correlationId);
  }

  /** PUT conveniente. */
  async put<T>(path: string, body?: unknown, correlationId?: string): Promise<ApiResult<T>> {
    return this.request<T>('PUT', path, body, correlationId);
  }

  /** DELETE conveniente. */
  async delete<T>(path: string, correlationId?: string): Promise<ApiResult<T>> {
    return this.request<T>('DELETE', path, undefined, correlationId);
  }

  /**
   * GET binario (visualizador PDF, Doc 16 §4.3): Bearer en memoria,
   * correlación y parseo de errores RFC 9457; devuelve la Response cruda
   * para leer el blob.
   */
  async getBlob(path: string, correlationId: string = generateCorrelationId()): Promise<Response> {
    const response = await this.sendWithAuth('GET', path, undefined, correlationId);
    if (response.status === 401 && this.canRefresh(path)) {
      const refreshed = await this.refreshSilently();
      if (refreshed) {
        const retry = await this.sendWithAuth('GET', path, undefined, correlationId);
        if (!retry.ok) {
          throw await this.toApiError(retry, correlationId);
        }
        return retry;
      }
    }
    if (!response.ok) {
      throw await this.toApiError(response, correlationId);
    }
    return response;
  }

  /**
   * Renovación silenciosa single-flight (Doc 16 §3.1 regla 3): un solo intento
   * concurrente; las peticiones en cola esperan el mismo resultado.
   * Devuelve true si la sesión quedó renovada.
   */
  async refreshSilently(notifyOnFailure = true): Promise<boolean> {
    if (this.refreshPromise !== null) {
      return this.refreshPromise;
    }
    this.refreshPromise = this.doRefresh(notifyOnFailure).finally(() => {
      this.refreshPromise = null;
    });
    return this.refreshPromise;
  }

  /**
   * Restaura la sesión al cargar la página (Doc 16 §3.1 regla 2): el token en
   * memoria se perdió, pero la cookie HttpOnly permite renovarlo. Sin cookie
   * válida no es un error: el usuario simplemente aún no ha iniciado sesión.
   */
  async restoreSession(): Promise<boolean> {
    return this.refreshSilently(false);
  }

  /**
   * Envía el refresh token por la cookie HttpOnly (credentials: 'include')
   * con la cabecera anti-CSRF. El backend rota el token y responde el nuevo
   * access token (Doc 04 §2.3).
   */
  private async doRefresh(notifyOnFailure: boolean): Promise<boolean> {
    const previousToken = getAccessToken();
    const correlationId = generateCorrelationId();
    try {
      const response = await this.fetchImpl(`${this.baseUrl}/api/v1/auth/refresh`, {
        method: 'POST',
        credentials: 'include',
        headers: this.authHeaders(null, correlationId, true)
      });
      if (!response.ok) {
        this.expireSession(notifyOnFailure);
        return false;
      }
      const tokens = (await response.json()) as { accessToken?: string; expiresAtUtc?: string };
      if (tokens.accessToken === undefined || tokens.expiresAtUtc === undefined) {
        this.expireSession(notifyOnFailure);
        return false;
      }
      const renewed = { accessToken: tokens.accessToken, expiresAtUtc: tokens.expiresAtUtc };
      setTokens(await this.restoreCompanyContext(previousToken, renewed));
      return true;
    } catch {
      this.expireSession(notifyOnFailure);
      return false;
    }
  }

  /**
   * El refresh token es global: el backend puede renovar un token SIN empresa
   * (Doc 16 §3.1). Si había un contexto de empresa activo se vuelve a emitir
   * para que la renovación no interrumpa al usuario. Tras recargar la página no
   * hay token previo y la empresa se toma de los metadatos de la sesión.
   */
  private async restoreCompanyContext(
    previousToken: string | null,
    renewed: SessionTokens
  ): Promise<SessionTokens> {
    const claims = decodeJwtPayload(renewed.accessToken);
    const companyId =
      previousToken !== null
        ? decodeJwtPayload(previousToken)['company_id']
        : readSessionMetadata(claims['sub'])?.activeCompanyId;
    const sessionId = claims['session_id'];
    if (typeof companyId !== 'string' || claims['company_id'] !== undefined || typeof sessionId !== 'string') {
      return renewed;
    }
    const response = await this.fetchImpl(`${this.baseUrl}/api/v1/auth/select-context`, {
      method: 'POST',
      credentials: 'include',
      headers: {
        ...this.authHeaders(renewed.accessToken, generateCorrelationId(), true),
        'Content-Type': 'application/json'
      },
      body: JSON.stringify({ sessionId, companyId })
    });
    if (!response.ok) {
      throw new Error('No se pudo restaurar el contexto de empresa.');
    }
    return (await response.json()) as SessionTokens;
  }

  /** Envía la petición con Authorization si hay token en memoria. */
  private async sendWithAuth(
    method: string,
    path: string,
    body: unknown,
    correlationId: string
  ): Promise<Response> {
    // Refresh preventivo si el token está por expirar (30 s de margen).
    if (isExpiringSoon() && this.canRefresh(path)) {
      await this.refreshSilently();
    }
    const headers = this.authHeaders(getAccessToken(), correlationId, CSRF_PROTECTED_PATHS.has(path));
    const init: RequestInit = { method, credentials: 'include', headers };
    if (body !== undefined) {
      // Sin esta cabecera ASP.NET Core rechaza el cuerpo con 415.
      headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }
    return this.fetchImpl(`${this.baseUrl}${path}`, init);
  }

  /** Cabeceras comunes: JSON, correlación, Bearer y anti-CSRF cuando aplica. */
  private authHeaders(
    accessToken: string | null,
    correlationId: string,
    includeCsrf: boolean
  ): Record<string, string> {
    const headers: Record<string, string> = {
      Accept: 'application/json',
      'X-Correlation-Id': correlationId
    };
    if (accessToken !== null) {
      headers.Authorization = `Bearer ${accessToken}`;
    }
    if (includeCsrf) {
      headers[CSRF_HEADER] = CSRF_HEADER_VALUE;
    }
    return headers;
  }

  /** Solo se intenta renovar en rutas que no validan credenciales. */
  private canRefresh(path: string): boolean {
    return !CREDENTIAL_PATHS.has(path);
  }

  /** Cierra la sesión en memoria y notifica al host (redirección al login). */
  private expireSession(notify: boolean): void {
    clearTokens();
    clearSessionMetadata();
    if (notify) {
      this.onSessionExpired?.();
    }
  }

  /** Parsea un ProblemDetails RFC 9457 (o un fallback seguro). */
  private async toApiError(response: Response, correlationId: string): Promise<ApiError> {
    let problem: ProblemDetails = {};
    try {
      const contentType = response.headers.get('content-type') ?? '';
      if (contentType.includes('json')) {
        problem = (await response.json()) as ProblemDetails;
      }
    } catch {
      // Cuerpo no parseable: se usa el fallback con el código de estado.
    }
    // El backend puede devolver su propio X-Correlation-Id; tiene prioridad
    // para que soporte técnico reconstruya la traza del lado del servidor.
    const backendCorrelationId = response.headers.get('X-Correlation-Id');
    return new ApiError(
      response.status,
      problem,
      backendCorrelationId ?? correlationId
    );
  }

  /** Parsea una respuesta 2xx (sin cuerpo → undefined, p. ej. 204 o 200 de anulación). */
  private async parseOk<T>(response: Response, correlationId: string): Promise<ApiResult<T>> {
    const text = await response.text();
    return { data: (text.length > 0 ? JSON.parse(text) : undefined) as T, correlationId };
  }
}

/** Describe un error del API en español (reexport para conveniencia de la UI). */
export function describeError(error: unknown): string {
  return describeApiError(error);
}
