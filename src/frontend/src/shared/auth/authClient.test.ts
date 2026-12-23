import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthClient } from './authClient';
import { clearTokens, getAccessToken, setTokens } from './tokenStore';

// Doc 16 §3.1 y §3.4: Bearer en memoria, CSRF en endpoints de sesión,
// renovación silenciosa single-flight y errores RFC 9457.

function jsonResponse(status: number, body: unknown, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers }
  });
}

/** Fetch de prueba programable por secuencia de respuestas. */
function sequenceFetch(responses: Array<(init: RequestInit, url: string) => Response>) {
  const calls: Array<{ init: RequestInit; url: string }> = [];
  const impl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const requestInit = init ?? {};
    calls.push({ init: requestInit, url });
    const next = responses.shift();
    if (next === undefined) {
      throw new Error('fetch inesperado: ' + url);
    }
    return next(requestInit, url);
  });
  return { impl, calls };
}

describe('AuthClient (Doc 16 §3.1/§3.4)', () => {
  beforeEach(() => {
    clearTokens();
  });

  afterEach(() => {
    clearTokens();
    vi.restoreAllMocks();
  });

  it('inyecta Authorization Bearer desde la memoria y X-Correlation-Id', async () => {
    setTokens({ accessToken: 'jwt-123', expiresAtUtc: '2099-01-01T00:00:00Z' });
    const { impl, calls } = sequenceFetch([
      () => jsonResponse(200, { ok: true })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    await client.get('/api/v1/empresas');

    expect(calls).toHaveLength(1);
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['Authorization']).toBe('Bearer jwt-123');
    expect(headers['X-Correlation-Id']).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/
    );
  });

  it('añade cabecera anti-CSRF (X-Requested-With) en endpoints de sesión', async () => {
    setTokens({ accessToken: 'jwt', expiresAtUtc: '2099-01-01T00:00:00Z' });
    const { impl, calls } = sequenceFetch([
      () => new Response(null, { status: 204 })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    await client.post('/api/v1/auth/logout');

    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['X-Requested-With']).toBe('CMP-SPA');
    expect(calls[0]!.init.credentials).toBe('include');
  });

  it('NO añade la cabecera anti-CSRF en endpoints comunes', async () => {
    const { impl, calls } = sequenceFetch([
      () => jsonResponse(200, { items: [] })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    await client.get('/api/v1/companies');

    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['X-Requested-With']).toBeUndefined();
  });

  it('ante 401 renueva silenciosamente con la cookie y reintenta una vez', async () => {
    setTokens({ accessToken: 'jwt-viejo', expiresAtUtc: '2099-01-01T00:00:00Z' });
    const { impl, calls } = sequenceFetch([
      () => jsonResponse(401, { title: 'No autorizado' }),
      () =>
        jsonResponse(200, {
          accessToken: 'jwt-nuevo',
          expiresAtUtc: '2099-01-01T00:00:00Z'
        }),
      () => jsonResponse(200, { ok: true })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    const result = await client.get<{ ok: boolean }>('/api/v1/companies');

    expect(result.data.ok).toBe(true);
    expect(getAccessToken()).toBe('jwt-nuevo');
    // 3 llamadas: original, refresh, reintento.
    expect(calls).toHaveLength(3);
    expect(calls[1]!.url).toContain('/api/v1/auth/refresh');
    expect(calls[1]!.init.credentials).toBe('include');
  });

  it('la renovación es single-flight: peticiones concurrentes comparten el refresh', async () => {
    setTokens({ accessToken: 'jwt-viejo', expiresAtUtc: '2099-01-01T00:00:00Z' });
    const calls: string[] = [];
    const impl = vi.fn(async (input: RequestInfo | URL): Promise<Response> => {
      const url = String(input);
      calls.push(url);
      if (url.includes('/auth/refresh')) {
        return jsonResponse(200, { accessToken: 'jwt-nuevo', expiresAtUtc: '2099-01-01T00:00:00Z' });
      }
      // La primera petición de cada flujo responde 401; los reintentos, 200.
      return calls.filter((c) => c === url).length === 1
        ? jsonResponse(401, {})
        : jsonResponse(200, { ok: true });
    });
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    const [a, b] = await Promise.all([
      client.get<{ ok: boolean }>('/api/v1/companies'),
      client.get<{ ok: boolean }>('/api/v1/companies')
    ]);
    expect(a.data.ok).toBe(true);
    expect(b.data.ok).toBe(true);
    // El refresh ocurre UNA sola vez pese a la concurrencia (single-flight).
    expect(calls.filter((c) => c.includes('/auth/refresh'))).toHaveLength(1);
  });

  it('si la renovación falla, expira la sesión y notifica al host', async () => {
    setTokens({ accessToken: 'jwt-viejo', expiresAtUtc: '2099-01-01T00:00:00Z' });
    const onSessionExpired = vi.fn();
    const { impl } = sequenceFetch([
      () => jsonResponse(401, {}),
      () => jsonResponse(401, { title: 'Sesión inválida' })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch, onSessionExpired });

    await expect(client.get('/api/v1/companies')).rejects.toThrow();
    expect(getAccessToken()).toBeNull();
    expect(onSessionExpired).toHaveBeenCalledTimes(1);
  });

  it('parsea errores RFC 9457 con correlationId', async () => {
    const { impl } = sequenceFetch([
      () =>
        jsonResponse(
          403,
          { title: 'Prohibido', detail: 'No tiene permisos', code: 'forbidden' },
          { 'X-Correlation-Id': '0198abcd-0000-7000-8000-000000000000' }
        )
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    const promise = client.get('/api/v1/companies');
    await expect(promise).rejects.toMatchObject({
      name: 'ApiError',
      status: 403,
      correlationId: '0198abcd-0000-7000-8000-000000000000'
    });
  });

  it('no intenta renovar cuando el propio refresh falla (evita bucles)', async () => {
    const { impl, calls } = sequenceFetch([
      () => jsonResponse(401, { title: 'Sesión inválida' })
    ]);
    const client = new AuthClient({ fetchImpl: impl as unknown as typeof fetch });

    await expect(
      client.post('/api/v1/auth/refresh')
    ).rejects.toMatchObject({ status: 401 });
    expect(calls).toHaveLength(1);
  });
});
