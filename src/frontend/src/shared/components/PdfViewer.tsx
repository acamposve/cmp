/**
 * Visualizador PDF integrado (Doc 16 §4.3): consume los endpoints seguros del
 * proxy de documentos (`/content`, `/download`) con Bearer en memoria. pdf.js
 * convierte cada página en una imagen y esta se muestra en un <iframe> con
 * sandbox total y CSP propia; jamás se usa <embed>/<object>.
 */
import { useEffect, useState } from 'react';
import type { AuthClient } from '../auth/authClient';
import { ErrorPanel } from './ErrorPanel';
import { openPdf, type PdfHandle } from './pdfRenderer';
import { common, pdfViewer } from '../i18n-es/messages';

/** Metadatos mínimos del documento para el visor. */
export interface DocumentRef {
  documentId: string;
  fileName: string;
  mimeType: string;
}

const MIN_ZOOM = 50;
const MAX_ZOOM = 400;
const ZOOM_STEP = 25;
const FRAME_HEIGHT = 600;

/** Documento del iframe: solo una imagen, sin scripts ni orígenes externos. */
function pageFrameHtml(imageUrl: string): string {
  return (
    '<!doctype html><html lang="es"><meta charset="utf-8">' +
    `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">` +
    `<style>body{margin:0}</style><img alt="" src="${imageUrl}"></html>`
  );
}

/**
 * Visor PDF integrado (Doc 16 §4.3) con navegación de páginas, zoom y descarga
 * del original. La URL del blob se revoca al cambiar de página y al desmontar.
 */
export function PdfViewer({
  client,
  document: doc,
  onClose
}: {
  client: AuthClient;
  document: DocumentRef;
  onClose: () => void;
}): React.JSX.Element {
  const [pdf, setPdf] = useState<PdfHandle | null>(null);
  const [page, setPage] = useState(1);
  const [zoom, setZoom] = useState(100);
  const [frameUrl, setFrameUrl] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);

  // Descarga autenticada y apertura del documento.
  useEffect(() => {
    let cancelled = false;
    let handle: PdfHandle | null = null;

    const load = async (): Promise<void> => {
      try {
        const response = await client.getBlob(`/api/v1/documents/${doc.documentId}/content`);
        const opened = await openPdf(await response.arrayBuffer());
        if (cancelled) {
          opened.destroy();
          return;
        }
        handle = opened;
        setPage(1);
        setPdf(opened);
      } catch (err) {
        if (!cancelled) {
          setError(err);
        }
      }
    };
    void load();

    return () => {
      cancelled = true;
      handle?.destroy();
    };
  }, [doc.documentId, client]);

  // Renderizado de la página visible.
  useEffect(() => {
    if (pdf === null) {
      return undefined;
    }
    let cancelled = false;
    let url: string | null = null;

    const render = async (): Promise<void> => {
      try {
        const image = await pdf.renderPage(page, zoom / 100);
        if (cancelled) {
          return;
        }
        url = URL.createObjectURL(new Blob([pageFrameHtml(image)], { type: 'text/html' }));
        setFrameUrl(url);
      } catch (err) {
        if (!cancelled) {
          setError(err);
        }
      }
    };
    void render();

    return () => {
      cancelled = true;
      if (url !== null) {
        URL.revokeObjectURL(url);
      }
    };
  }, [pdf, page, zoom]);

  const fitToPage = async (): Promise<void> => {
    if (pdf !== null) {
      const fitted = Math.floor((FRAME_HEIGHT / (await pdf.pageHeight(page))) * 100);
      setZoom(Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, fitted)));
    }
  };

  if (error !== null) {
    return (
      <section className="cmp-pdf-viewer">
        <ErrorPanel error={error} onRetry={onClose} />
      </section>
    );
  }

  if (pdf === null || frameUrl === null) {
    return (
      <section className="cmp-pdf-viewer" role="status">
        <p>{common.loading}</p>
      </section>
    );
  }

  return (
    <section className="cmp-pdf-viewer" aria-label={`${common.pdfViewerTitle}: ${doc.fileName}`}>
      <header>
        <h2>{doc.fileName}</h2>
        <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>
          {pdfViewer.previousPage}
        </button>
        <label>
          {pdfViewer.page}
          <input
            type="number"
            min={1}
            max={pdf.pageCount}
            value={page}
            onChange={(event) => {
              const target = Number(event.target.value);
              if (Number.isInteger(target) && target >= 1 && target <= pdf.pageCount) {
                setPage(target);
              }
            }}
          />
        </label>
        <span>{pdfViewer.pageOf(page, pdf.pageCount)}</span>
        <button type="button" disabled={page >= pdf.pageCount} onClick={() => setPage(page + 1)}>
          {pdfViewer.nextPage}
        </button>
        <button type="button" disabled={zoom <= MIN_ZOOM} onClick={() => setZoom(Math.max(MIN_ZOOM, zoom - ZOOM_STEP))}>
          {pdfViewer.zoomOut}
        </button>
        <output aria-label={pdfViewer.zoom}>{zoom} %</output>
        <button type="button" disabled={zoom >= MAX_ZOOM} onClick={() => setZoom(Math.min(MAX_ZOOM, zoom + ZOOM_STEP))}>
          {pdfViewer.zoomIn}
        </button>
        <button type="button" onClick={() => void fitToPage()}>
          {pdfViewer.fitPage}
        </button>
        <button type="button" onClick={() => void downloadDocument(client, doc).catch(setError)}>
          {common.download}
        </button>
        <button type="button" onClick={onClose}>
          {common.close}
        </button>
      </header>
      {/* iframe sandbox sin allow-scripts: el PDF jamás ejecuta código (Doc 16 §4.3). */}
      <iframe src={frameUrl} sandbox="" title={doc.fileName} width="100%" height={FRAME_HEIGHT} />
    </section>
  );
}

/** Descarga el documento vía /download con el nombre original. */
export async function downloadDocument(client: AuthClient, doc: DocumentRef): Promise<void> {
  const response = await client.getBlob(`/api/v1/documents/${doc.documentId}/download`);
  const blob = await response.blob();
  const url = URL.createObjectURL(blob);
  try {
    const anchor = window.document.createElement('a');
    anchor.href = url;
    anchor.download = doc.fileName;
    anchor.click();
  } finally {
    URL.revokeObjectURL(url);
  }
}
