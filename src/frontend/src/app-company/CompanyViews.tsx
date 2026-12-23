/**
 * Portal de Empresa (Doc 16 §2.3): vistas de Company Administrator y usuarios
 * de la empresa del contexto activo (RLS). Vistas de negocio W4-T6: resumen,
 * facturas (cero importes), licencias, documentos con visor PDF y usuarios.
 */
import { useState } from 'react';
import { PortalLayout, type PortalNavItem } from '../shared/components/PortalLayout';
import { ResourceList } from '../shared/components/ResourceList';
import { PdfViewer, downloadDocument } from '../shared/components/PdfViewer';
import type { DocumentRef } from '../shared/components/PdfViewer';
import type { AuthClient } from '../shared/auth/authClient';
import { formatDate } from '../shared/formatting/formatters';
import { company, common } from '../shared/i18n-es/messages';


/** Navegación del Portal de Empresa (Doc 16 §2.3). */
const NAV_ITEMS: PortalNavItem[] = [
  { to: '/empresa', label: company.dashboard },
  { to: '/empresa/perfil', label: company.profile },
  { to: '/empresa/facturas', label: company.invoices },
  { to: '/empresa/licencias', label: company.licenses },
  { to: '/empresa/documentos', label: company.documents },
  { to: '/empresa/usuarios', label: company.users }
];

/** Props comunes de las vistas del Portal de Empresa. */
export interface CompanyViewProps {
  client: AuthClient;
}

export function CompanyLayout(): React.JSX.Element {
  return <PortalLayout portalName={company.portalName} items={NAV_ITEMS} />;
}

/** Resumen de la empresa del contexto activo (contadores, sin importes). */
export function CompanyDashboard(): React.JSX.Element {
  return (
    <section>
      <h1>{company.dashboard}</h1>
      <p>Resumen operativo de la empresa del contexto activo (RLS).</p>
    </section>
  );
}

/** Perfil de la empresa (Doc 03). */
export function CompanyProfile({ client }: CompanyViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{company.profile}</h1>
      <ResourceList
        client={client}
        path="/api/v1/companies"
        queryKey="company-profile"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'name', label: 'Nombre' },
          { key: 'status', label: 'Estado' }
        ]}
      />
    </section>
  );
}

/** Facturas de la empresa (estados y fechas; importes solo en el PDF). */
export function CompanyInvoices({ client }: CompanyViewProps): React.JSX.Element {
  const [viewerDoc, setViewerDoc] = useState<DocumentRef | null>(null);

  return (
    <section>
      <h1>{company.invoices}</h1>
      <ResourceList
        client={client}
        path="/api/v1/billing/invoices"
        queryKey="company-invoices"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'invoiceNumber', label: 'Número' },
          { key: 'status', label: 'Estado' },
          { key: 'issuedAtUtc', label: 'Emisión', render: (row) => formatDate((row as { issuedAtUtc?: string }).issuedAtUtc ?? '') },
          {
            key: 'pdf',
            label: 'Documento',
            render: (row) => (
              <button
                type="button"
                onClick={() =>
                  setViewerDoc({
                    documentId: String((row as { documentId?: string }).documentId ?? ''),
                    fileName: `factura-${String((row as { invoiceNumber?: string }).invoiceNumber ?? '')}.pdf`,
                    mimeType: 'application/pdf'
                  })
                }
              >
                {common.pdfViewerTitle}
              </button>
            )
          }
        ]}
      />
      {viewerDoc !== null ? (
        <PdfViewer client={client} document={viewerDoc} onClose={() => setViewerDoc(null)} />
      ) : null}
    </section>
  );
}

/** Licencias de la empresa (Doc 07). */
export function CompanyLicenses({ client }: CompanyViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{company.licenses}</h1>
      <ResourceList
        client={client}
        path="/api/v1/licenses"
        queryKey="company-licenses"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'productName', label: 'Producto' },
          { key: 'status', label: 'Estado' },
          { key: 'expiresAtUtc', label: 'Vence', render: (row) => formatDate((row as { expiresAtUtc?: string }).expiresAtUtc ?? '') }
        ]}
      />
    </section>
  );
}

/** Documentos de la empresa con visor PDF integrado (Doc 12, Doc 16 §4.3). */
export function CompanyDocuments({ client }: CompanyViewProps): React.JSX.Element {
  const [viewerDoc, setViewerDoc] = useState<DocumentRef | null>(null);

  return (
    <section>
      <h1>{company.documents}</h1>
      <ResourceList
        client={client}
        path="/api/v1/documents"
        queryKey="company-documents"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'fileName', label: 'Archivo' },
          { key: 'mimeType', label: 'Tipo' },
          { key: 'createdAtUtc', label: 'Alta', render: (row) => formatDate((row as { createdAtUtc?: string }).createdAtUtc ?? '') },
          {
            key: 'actions',
            label: 'Acciones',
            render: (row) => (
              <button
                type="button"
                onClick={() =>
                  void downloadDocument(client, {
                    documentId: String((row as { id?: string }).id ?? ''),
                    fileName: String((row as { fileName?: string }).fileName ?? 'documento.pdf'),
                    mimeType: 'application/pdf'
                  })
                }
              >
                {common.download}
              </button>
            )
          }
        ]}
      />
      {viewerDoc !== null ? (
        <PdfViewer client={client} document={viewerDoc} onClose={() => setViewerDoc(null)} />
      ) : null}
    </section>
  );
}

/** Usuarios de la empresa (Doc 04 §2.2). */
export function CompanyUsers({ client }: CompanyViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{company.users}</h1>
      <ResourceList
        client={client}
        path="/api/v1/memberships"
        queryKey="company-users"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'displayName', label: 'Nombre' },
          { key: 'role', label: 'Rol' },
          { key: 'status', label: 'Estado' }
        ]}
      />
    </section>
  );
}

