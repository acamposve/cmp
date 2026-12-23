/**
 * Motor de renderizado PDF (Doc 16 §4.3 regla 3): pdf.js interpreta el archivo
 * en su worker y cada página se entrega como imagen inerte. El visor muestra
 * esa imagen dentro de un iframe sandbox: el PDF original jamás llega al DOM.
 */

/** Documento abierto, listo para renderizar páginas bajo demanda. */
export interface PdfHandle {
  pageCount: number;
  /** Alto de la página en píxeles CSS a escala 1 (para "ajustar a página"). */
  pageHeight: (pageNumber: number) => Promise<number>;
  /** Renderiza una página a la escala indicada y devuelve un PNG (data URL). */
  renderPage: (pageNumber: number, scale: number) => Promise<string>;
  destroy: () => void;
}

/** Abre un PDF ya descargado por el proxy autenticado. */
export async function openPdf(data: ArrayBuffer): Promise<PdfHandle> {
  // Carga diferida: pdf.js solo se descarga cuando se abre el visor.
  const pdfjs = await import('pdfjs-dist');
  pdfjs.GlobalWorkerOptions.workerSrc = new URL(
    'pdfjs-dist/build/pdf.worker.min.mjs',
    import.meta.url
  ).toString();

  const task = pdfjs.getDocument({ data });
  const pdf = await task.promise;

  return {
    pageCount: pdf.numPages,
    pageHeight: async (pageNumber) => (await pdf.getPage(pageNumber)).getViewport({ scale: 1 }).height,
    renderPage: async (pageNumber, scale) => {
      const page = await pdf.getPage(pageNumber);
      const viewport = page.getViewport({ scale });
      const canvas = document.createElement('canvas');
      canvas.width = Math.ceil(viewport.width);
      canvas.height = Math.ceil(viewport.height);
      await page.render({ canvas, viewport }).promise;
      return canvas.toDataURL('image/png');
    },
    destroy: () => void task.destroy()
  };
}
