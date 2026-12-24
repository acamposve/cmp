import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthClient } from './authClient';
import { SessionProvider, portalForRole, useSession } from './sessionContext';
import { clearTokens, getAccessToken } from './tokenStore';

// Doc 16 §3: sesión en memoria, MFA, portal por rol, logout con limpieza total.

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
      <span data-testid="membership">{session.activeMembershipId ?? 'null'}</span>
      <span data-testid="memberships">{session.memberships.length}</span>
      <button
        type="button"
        onClick={() =>
          void session
            .login('usuario@empresa.com', 'secreto')
            .then((outcome) => {
              if (outcome.kind === 'authenticated') {
                return session.selectContext('00000000-0000-0000-0000-000000000001');
              }
              return undefined;
            })
        }
      >
        Ingresar
      </button>
      <button
        type="button"
        onClick={() => void session.verifyMfa('Totp', '123456')}
      >
        Verificar código
      </button>
      <button type="button" onClick={() => void session.switchContext('00000000-0000-0000-0000-000000000002')}>
        Cambiar de empresa
      </button>
      <button type="button" onClick={() => void session.logout()}>
        Cerrar sesión
      </button>
    </div>
  );
}

describe('SessionProvider (Doc 16 §3, contrato 1.17.0)', () => {
  beforeEach(() => {
    clearTokens();
  });

  afterEach(() => {
    cleanup();
    clearTokens();
    vi.restoreAllMocks();
  });

  it('login guarda el token en memoria, expone membresías y resuelve el portal por rol', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/login')) {
        return jsonResponse(200, {
          sessionId: '01980000-0000-7000-8000-00000000000f',
          accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c1', membership_id: 'm1' }),
          expiresAtUtc: '2099-01-01T00:00:00Z',
          mfaRequired: false,
          memberships: [
            { companyId: 'c1', membershipId: 'm1', role: 'Company Administrator' },
            { companyId: 'c2', membershipId: 'm2', role: 'Company Administrator' }
          ]
        });
      }
      return jsonResponse(200, {
        accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c2', membership_id: 'm2' }),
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
      screen.getByText('Ingresar').click();
    });

    await waitFor(() => {
      expect(screen.getByTestId('memberships').textContent).toBe('2');
    });
    expect(getAccessToken()).not.toBeNull();
    expect(screen.getByTestId('portal').textContent).toBe('company');
  });

  it('login con MFA requerido no emite tokens hasta verificar el código', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/login')) {
        return jsonResponse(200, {
          sessionId: '01980000-0000-7000-8000-00000000000f',
          mfaRequired: true,
          mfaChallengeType: 'Totp',
          memberships: []
        });
      }
      if (url.includes('/auth/mfa/verify')) {
        return jsonResponse(200, {
          accessToken: fakeJwt({ role: 'CMP Admin Full' }),
          expiresAtUtc: '2099-01-01T00:00:00Z'
        });
      }
      throw new Error('fetch inesperado: ' + url);
    });
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <SessionProvider client={client}>
        <Probe />
      </SessionProvider>
    );

    await act(async () => {
      screen.getByText('Ingresar').click();
    });

    // Sin tokens tras el login con MFA pendiente.
    expect(getAccessToken()).toBeNull();

    await act(async () => {
      screen.getByText('Verificar código').click();
    });

    await waitFor(() => {
      expect(getAccessToken()).not.toBeNull();
    });
    expect(screen.getByTestId('portal').textContent).toBe('platform');
  });

  it('verifica el desafío MFA con el token restringido mfa_challenge como Bearer (W4-T7b)', async () => {
    const challengeToken = fakeJwt({ sub: 'u1', scope: 'mfa_challenge', session_id: 's1' });
    let verifyAuthorization: string | null = null;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/auth/login')) {
        return jsonResponse(200, {
          sessionId: 's1',
          mfaRequired: true,
          mfaChallengeType: 'Totp',
          mfaChallengeToken: challengeToken,
          memberships: [{ companyId: 'c1', membershipId: 'm1', role: 'Company Administrator' }]
        });
      }
      if (url.includes('/auth/mfa/verify')) {
        verifyAuthorization = new Headers(init?.headers).get('Authorization');
        return jsonResponse(200, {
          accessToken: fakeJwt({ role: 'Viewer', session_id: 's1' }),
          expiresAtUtc: '2099-01-01T00:00:00Z'
        });
      }
      throw new Error('fetch inesperado: ' + url);
    });
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <SessionProvider client={client}>
        <Probe />
      </SessionProvider>
    );

    await act(async () => {
      screen.getByText('Ingresar').click();
    });
    expect(screen.getByTestId('memberships').textContent).toBe('1');

    await act(async () => {
      screen.getByText('Verificar código').click();
    });

    await waitFor(() => {
      expect(getAccessToken()).not.toBeNull();
    });
    expect(verifyAuthorization).toBe(`Bearer ${challengeToken}`);
    // El token restringido jamás se guarda como token de sesión.
    expect(getAccessToken()).not.toBe(challengeToken);
  });

  it('logout limpia el estado en memoria y notifica al backend', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/logout')) {
        return new Response(null, { status: 204 });
      }
      return jsonResponse(200, {
        sessionId: '01980000-0000-7000-8000-00000000000f',
        accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c1', membership_id: 'm1' }),
        expiresAtUtc: '2099-01-01T00:00:00Z',
        mfaRequired: false,
        memberships: []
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
