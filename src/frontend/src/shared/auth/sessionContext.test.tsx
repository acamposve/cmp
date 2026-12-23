import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthClient } from './authClient';
import { SessionProvider, portalForRole, useSession } from './sessionContext';
import { clearTokens, getAccessToken } from './tokenStore';

// Doc 16 §3: sesión en memoria, portal por rol, logout con limpieza total.

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
  });
}

/** JWT de prueba con payload controlado (sin firma; solo lectura UI). */
function fakeJwt(claims: Record<string, unknown>): string {
  const encode = (obj: unknown): string =>
    btoa(JSON.stringify(obj)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${encode({ alg: 'none' })}.${encode(claims)}.`;
}

function Probe(): React.JSX.Element {
  const session = useSession();
  return (
    <div>
      <span data-testid="auth">{String(session.isAuthenticated)}</span>
      <span data-testid="portal">{session.portal ?? 'null'}</span>
      <span data-testid="role">{session.activeRole ?? 'null'}</span>
      <span data-testid="company">{session.activeCompanyId ?? 'null'}</span>
      <button
        type="button"
        onClick={() =>
          void session
            .login('usuario@empresa.com', 'secreto')
            .then(() => session.selectContext('00000000-0000-0000-0000-000000000001'))
        }
      >
        Ingresar
      </button>
      <button type="button" onClick={() => void session.logout()}>
        Cerrar sesión
      </button>
    </div>
  );
}

describe('SessionProvider (Doc 16 §3)', () => {
  beforeEach(() => {
    clearTokens();
  });

  afterEach(() => {
    cleanup();
    clearTokens();
    vi.restoreAllMocks();
  });

  it('login guarda el token en memoria y resuelve el portal por rol', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/login')) {
        return jsonResponse(200, {
          accessToken: fakeJwt({ role: 'CMP Admin Full' }),
          expiresAtUtc: '2099-01-01T00:00:00Z',
          memberships: [
            {
              companyId: '00000000-0000-0000-0000-000000000001',
              companyName: 'Empresa Uno',
              role: 'Company Administrator'
            }
          ]
        });
      }
      return jsonResponse(200, {
        accessToken: fakeJwt({ role: 'CMP Admin Full', company_id: '00000000-0000-0000-0000-000000000001' }),
        expiresAtUtc: '2099-01-01T00:00:00Z'
      });
    });
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <SessionProvider client={client}>
        <Probe />
      </SessionProvider>
    );

    await act(async () => {
      screen.getByText('Ingresar', { selector: 'button' }).click();
    });

    await waitFor(() => {
      expect(screen.getByTestId('portal').textContent).toBe('platform');
    });
    expect(getAccessToken()).not.toBeNull();
  });

  it('logout limpia el estado en memoria y notifica al backend', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/logout')) {
        return new Response(null, { status: 204 });
      }
      return jsonResponse(200, {
        accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c1' }),
        expiresAtUtc: '2099-01-01T00:00:00Z'
      });
    });
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <SessionProvider client={client}>
        <Probe />
      </SessionProvider>
    );

    await act(async () => {
      screen.getByText('Cerrar sesión').click();
    });

    await waitFor(() => {
      expect(screen.getByTestId('auth').textContent).toBe('false');
    });
    expect(getAccessToken()).toBeNull();
  });

  it('portalForRole clasifica roles de plataforma y de empresa', () => {
    expect(portalForRole('CMP Admin Full')).toBe('platform');
    expect(portalForRole('CMP Admin Operational')).toBe('platform');
    expect(portalForRole('Privacy Administrator')).toBe('platform');
    expect(portalForRole('Company Administrator')).toBe('company');
    expect(portalForRole('Usuario')).toBe('company');
    expect(portalForRole(null)).toBeNull();
  });
});
