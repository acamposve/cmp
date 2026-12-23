import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { AuthClient } from '../auth/authClient';
import { PdfViewer } from './PdfViewer';
import { clearTokens } from '../auth/tokenStore';

// jsdom no tiene canvas: pdf.js se sustituye aquí y se ejercita en E2E-7.
vi.mock('./pdfRenderer', () => ({
  openPdf: async () => ({
    pageCount: 1,
    pageHeight: async () => 800,
    renderPage: async () => 'data:image/png;base64,',
    destroy: () => undefined
  })
}));

// Doc 16 §4.3 / U9: visor PDF integrado con blob autenticado y sandbox.

describe('PdfViewer (Doc 16 §4.3, U9)', () => {
  beforeAll(() => {
    // jsdom no implementa createObjectURL/revokeObjectURL: stub mínimo.
    Object.defineProperty(URL, 'createObjectURL', {
      writable: true,
      value: vi.fn(() => 'blob:mock-url')
    });
    Object.defineProperty(URL, 'revokeObjectURL', {
      value: () => undefined
    });
  });

  afterEach(() => {
    cleanup();
    clearTokens();
    vi.restoreAllMocks();
  });

  it('descarga el PDF autenticado y lo muestra en iframe sandbox', async () => {
    const pdfBytes = new Uint8Array([0x25, 0x50, 0x44, 0x46]); // %PDF
    const fetchMock = vi.fn(async (_input: RequestInfo | URL): Promise<Response> =>
      new Response(pdfBytes, {
        status: 200,
        headers: { 'Content-Type': 'application/pdf' }
      })
    );
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <PdfViewer
        client={client}
        document={{ documentId: 'd1', fileName: 'factura-001.pdf', mimeType: 'application/pdf' }}
        onClose={() => undefined}
      />
    );

    await waitFor(() => {
      expect(screen.getByTitle('factura-001.pdf')).toBeDefined();
    });

    // La petición fue al proxy seguro de contenido con Bearer.
    expect(fetchMock.mock.calls.some((call) => String(call[0] as RequestInfo | URL).includes('/documents/d1/content'))).toBe(true);

    // El iframe es sandbox sin allow-scripts (CSP estricta, Doc 16 §4.3).
    const iframe = screen.getByTitle('factura-001.pdf') as HTMLIFrameElement;
    expect(iframe.getAttribute('sandbox')).toBe('');
    expect(iframe.getAttribute('src')).toMatch(/^blob:/);
  });

  it('muestra el ErrorPanel en español ante un fallo del proxy', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL): Promise<Response> =>
      new Response(JSON.stringify({ title: 'Prohibido', detail: 'No tiene permisos' }), {
        status: 403,
        headers: { 'Content-Type': 'application/json' }
      })
    );
    const client = new AuthClient({ fetchImpl: fetchMock as unknown as typeof fetch });

    render(
      <PdfViewer
        client={client}
        document={{ documentId: 'd2', fileName: 'doc.pdf', mimeType: 'application/pdf' }}
        onClose={() => undefined}
      />
    );

    await waitFor(() => {
      expect(screen.getByRole('alert')).toBeDefined();
    });
    expect(screen.getByText('No tiene permisos')).toBeDefined();
  });
});
