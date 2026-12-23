import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { SessionProvider } from '../shared/auth/sessionContext';
import { RequirePortal } from './RequireAuth';
import { AuthClient } from '../shared/auth/authClient';
import { clearTokens, setTokens } from '../shared/auth/tokenStore';

// Doc 16 §5.1 U11 / §2.3: guardas de ruta por portal; un Company Administrator
// jamás accede a rutas de plataforma (redirección a su portal).

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
  });
}

function fakeJwt(claims: Record<string, unknown>): string {
  const encode = (obj: unknown): string =>
    btoa(JSON.stringify(obj)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${encode({ alg: 'none' })}.${encode(claims)}.`;
}

function setSessionRole(role: string): void {
  setTokens({
    accessToken: fakeJwt({ role, company_id: '00000000-0000-0000-0000-000000000001' }),
    expiresAtUtc: '2099-01-01T00:00:00Z'
  });
}

function renderRoutesAt(path: string): void {
  const fetchMock = async (): Promise<Response> => jsonResponse(200, {});
  const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });
  render(
    <SessionProvider client={client}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route
            path="/plataforma"
            element={
              <RequirePortal portal="platform">
                <div>vista-plataforma</div>
              </RequirePortal>
            }
          />
          <Route
            path="/empresa"
            element={
              <RequirePortal portal="company">
                <div>vista-empresa</div>
              </RequirePortal>
            }
          />
          <Route path="/login" element={<div>vista-login</div>} />
          <Route path="/sin-permisos" element={<div>vista-sin-permisos</div>} />
        </Routes>
      </MemoryRouter>
    </SessionProvider>
  );
}

describe('Guardas de ruta por portal (Doc 16 §2.3/§5.1)', () => {
  beforeEach(() => {
    clearTokens();
  });

  afterEach(() => {
    cleanup();
    clearTokens();
  });

  it('sin sesión redirige al login', () => {
    renderRoutesAt('/plataforma');
    expect(screen.getByText('vista-login')).toBeDefined();
  });

  it('Company Administrator no accede a rutas de plataforma (redirige a su portal)', () => {
    setSessionRole('Company Administrator');
    renderRoutesAt('/plataforma');
    expect(screen.getByText('vista-empresa')).toBeDefined();
    expect(screen.queryByText('vista-plataforma')).toBeNull();
  });

  it('CMP Admin accede al Portal de Plataforma', () => {
    setSessionRole('CMP Admin Full');
    renderRoutesAt('/plataforma');
    expect(screen.getByText('vista-plataforma')).toBeDefined();
  });

  it('CMP Admin no accede a rutas del Portal de Empresa', () => {
    setSessionRole('CMP Admin Full');
    renderRoutesAt('/empresa');
    expect(screen.getByText('vista-plataforma')).toBeDefined();
    expect(screen.queryByText('vista-empresa')).toBeNull();
  });
});
