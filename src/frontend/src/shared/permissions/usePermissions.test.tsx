import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthClient } from '../auth/authClient';
import { SessionProvider, useSession } from '../auth/sessionContext';
import { usePermissions } from './usePermissions';
import { clearTokens } from '../auth/tokenStore';

// Doc 16 §5.1 / U10: permisos efectivos desde el backend (Doc 05 §5.3).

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

function PermissionProbe({ client, permission }: { client: AuthClient; permission: string }): React.JSX.Element {
  const { can, isLoading } = usePermissions(client);
  return (
    <div>
      <span data-testid="loading">{String(isLoading)}</span>
      <span data-testid="result">{can(permission) ? 'permitido' : 'denegado'}</span>
    </div>
  );
}

describe('usePermissions — permisos efectivos (Doc 16 §5.1, U10)', () => {
  afterEach(() => {
    cleanup();
    clearTokens();
    vi.restoreAllMocks();
  });

  it('consulta el endpoint de permisos efectivos de la membresía activa', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/auth/login')) {
        return new Response(
          JSON.stringify({
            sessionId: '01980000-0000-7000-8000-00000000000f',
            accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c1', membership_id: 'm1' }),
            expiresAtUtc: '2099-01-01T00:00:00Z',
            mfaRequired: false,
            memberships: [{ companyId: 'c1', membershipId: 'm1', role: 'Company Administrator' }]
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }
      if (url.includes('/auth/select-context')) {
        return jsonResponse(200, {
          accessToken: fakeJwt({ role: 'Company Administrator', company_id: 'c1', membership_id: 'm1' }),
          expiresAtUtc: '2099-01-01T00:00:00Z'
        });
      }
      if (url.includes('/effective-permissions')) {
        return jsonResponse(200, { permissions: ['invoices.read', 'documents.upload'] });
      }
      throw new Error('fetch inesperado: ' + url);
    });
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    function Host(): React.JSX.Element {
      const { login, selectContext } = useSession();
      return (
        <div>
          <button
            type="button"
            onClick={() =>
              void login('u@e.com', 'p').then(() => selectContext('c1'))
            }
          >
            entrar
          </button>
          <PermissionProbe client={client} permission="invoices.read" />
          <PermissionProbe client={client} permission="documents.delete" />
        </div>
      );
    }

    render(
      <QueryClientProvider client={new QueryClient()}>
        <SessionProvider client={client}>
          <Host />
        </SessionProvider>
      </QueryClientProvider>
    );

    await act(async () => {
      screen.getByText('entrar').click();
    });

    await waitFor(() => {
      expect(screen.getAllByTestId('result')[0]?.textContent).toBe('permitido');
    });
    expect(screen.getAllByTestId('result')[1]?.textContent).toBe('denegado');
    // La consulta fue al endpoint de la membresía activa (Doc 05 §5.3).
    expect(
      fetchMock.mock.calls.some((call) => String(call[0] as RequestInfo | URL).includes('/memberships/m1/effective-permissions'))
    ).toBe(true);
  });
});

