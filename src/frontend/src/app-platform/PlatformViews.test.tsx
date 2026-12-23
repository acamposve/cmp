import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthClient } from '../shared/auth/authClient';
import {
  PlatformCompanies,
  PlatformDashboard,
  PlatformInvoices
} from './PlatformViews';
import { SessionProvider } from '../shared/auth/sessionContext';
import { clearTokens } from '../shared/auth/tokenStore';

// Doc 16 §5.2 / U12: vistas de negocio del Portal de Plataforma.

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
  });
}

describe('Vistas de negocio del Portal de Plataforma (Doc 16 §5.2, U12)', () => {
  afterEach(() => {
    cleanup();
    clearTokens();
    vi.restoreAllMocks();
  });

  it('el dashboard muestra contadores enteros formateados (1.234)', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL): Promise<Response> =>
      jsonResponse(200, { activeCompanies: 1234, pendingInvoices: 56 })
    );
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <QueryClientProvider client={new QueryClient()}>
        <PlatformDashboard client={client} />
      </QueryClientProvider>
    );

    await waitFor(() => {
      expect(screen.getByText('1.234')).toBeDefined();
    });
    expect(screen.getByText('56')).toBeDefined();
  });

  it('la vista de facturas NO muestra importes (constitution §2.2)', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL): Promise<Response> =>
      jsonResponse(200, [
        { id: 'i1', externalDocumentRef: 'F-001', status: 'Pending', issuedAt: '2026-12-01T10:00:00Z', totalAmount: 9999.99 }
      ])
    );
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <QueryClientProvider client={new QueryClient()}>
        <SessionProvider client={client}>
          <PlatformInvoices client={client} />
        </SessionProvider>
      </QueryClientProvider>
    );

    await waitFor(() => {
      expect(screen.getByText('F-001')).toBeDefined();
    });
    // El importe jamás aparece en la UI del portal de plataforma.
    expect(screen.queryByText(/9999|9\.999/)).toBeNull();
  });

  it('las empresas se listan con fecha DD/MM/YYYY', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL): Promise<Response> =>
      jsonResponse(200, [
        { id: 'c1', legalName: 'Empresa Uno', status: 'Active', registeredAtUtc: '2026-12-07T15:30:00Z' }
      ])
    );
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <QueryClientProvider client={new QueryClient()}>
        <PlatformCompanies client={client} />
      </QueryClientProvider>
    );

    await waitFor(() => {
      expect(screen.getByText('Empresa Uno')).toBeDefined();
    });
    expect(screen.getByText('07/12/2026')).toBeDefined();
  });
});
