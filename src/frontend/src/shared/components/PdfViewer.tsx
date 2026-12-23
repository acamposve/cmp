/**
 * Visualizador PDF integrado (Doc 16 §4.3): consume los endpoints seguros del
 * proxy de documentos (`/content`, `/download`) con Bearer en memoria y
 * renderiza bajo CSP estricta (sin scripts inline ni objetos embebidos).
 * El PDF se descarga como blob autenticado y se muestra en un <iframe> con
 * sandbox; jamás se usa <embed>/<object> ni data: URLs.
 */
import { useEffect, useState } from 'react';
import type { AuthClient } from '../auth/authClient';
import { ErrorPanel } from './ErrorPanel';
import { common } from '../i18n-es/messages';

/** Metadatos mínimos del documento para el visor. */
export interface DocumentRef {
  documentId: string;
  fileName: string;
  mimeType: string;
}

/** Estados del visor. */
type ViewerState =
  | { kind: 'loading' }
  | { kind: 'ready'; blobUrl: string }
  | { kind: 'error'; error: unknown };

/**
 * Visor PDF integrado (Doc 16 §4.3): descarga el contenido vía el proxy
 * seguro con el token en memoria y lo muestra en un iframe sandbox.
 * La URL del blob se revoca al desmontar (sin fugas de memoria).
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
  const [state, setState] = useState<ViewerState>({ kind: 'loading' });

  useEffect(() => {
    let blobUrl: string | null = null;
    let cancelled = false;

    const load = async (): Promise<void> => {
      try {
        const response = await client.getBlob(`/api/v1/documents/${doc.documentId}/content`);
        if (cancelled) {
          return;
        }
        const blob = await response.blob();
        // El tipo MIME se fuerza al declarado por el backend (jamás text/html).
        const safeBlob = new Blob([blob], { type: doc.mimeType });
        const url = URL.createObjectURL(safeBlob);
        blobUrl = url;
        setState({ kind: 'ready', blobUrl: url });
      } catch (error) {
        if (!cancelled) {
          setState({ kind: 'error', error });
        }
      }
    };
    void load();

    return () => {
      cancelled = true;
      if (blobUrl !== null) {
        URL.revokeObjectURL(blobUrl);
      }
    };
  }, [doc.documentId, doc.mimeType, client]);

  if (state.kind === 'loading') {
    return (
      <section className="cmp-pdf-viewer" role="status">
        <p>{common.loading}</p>
      </section>
    );
  }

  if (state.kind === 'error') {
    return (
      <section className="cmp-pdf-viewer">
        <ErrorPanel error={state.error} onRetry={onClose} />
      </section>
    );
  }

  return (
    <section className="cmp-pdf-viewer" aria-label={`${common.pdfViewerTitle}: ${doc.fileName}`}>
      <header>
        <h2>{doc.fileName}</h2>
        <button type="button" onClick={onClose}>
          {common.close}
        </button>
      </header>
      {/* iframe sandbox sin allow-scripts: el PDF jamás ejecuta código (Doc 16 §4.3). */}
      <iframe
        src={state.blobUrl}
        sandbox=""
        title={doc.fileName}
        width="100%"
        height="600"
      />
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
