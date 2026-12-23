/**
 * Portal de Empresa (Doc 16 §2.3): vistas de Company Administrator y usuarios
 * de la empresa del contexto activo (RLS). W4-T5 entrega el layout y
 * navegación; las vistas de negocio llegan en W4-T6.
 */
import { PortalLayout, type PortalNavItem } from '../shared/components/PortalLayout';
import { company } from '../shared/i18n-es/messages';

/** Navegación del Portal de Empresa (Doc 16 §2.3). */
const NAV_ITEMS: PortalNavItem[] = [
  { to: '/empresa', label: company.dashboard },
  { to: '/empresa/perfil', label: company.profile },
  { to: '/empresa/facturas', label: company.invoices },
  { to: '/empresa/licencias', label: company.licenses },
  { to: '/empresa/documentos', label: company.documents },
  { to: '/empresa/usuarios', label: company.users }
];

/** Placeholder de vista hasta W4-T6 (sin lógica de negocio en el cliente). */
function PlaceholderView({ title }: { title: string }): React.JSX.Element {
  return (
    <section>
      <h1>{title}</h1>
      <p>Disponible en la siguiente entrega (W4-T6).</p>
    </section>
  );
}

export function CompanyLayout(): React.JSX.Element {
  return <PortalLayout portalName={company.portalName} items={NAV_ITEMS} />;
}

export function CompanyDashboard(): React.JSX.Element {
  return <PlaceholderView title={company.dashboard} />;
}

export function CompanyProfile(): React.JSX.Element {
  return <PlaceholderView title={company.profile} />;
}

export function CompanyInvoices(): React.JSX.Element {
  return <PlaceholderView title={company.invoices} />;
}

export function CompanyLicenses(): React.JSX.Element {
  return <PlaceholderView title={company.licenses} />;
}

export function CompanyDocuments(): React.JSX.Element {
  return <PlaceholderView title={company.documents} />;
}

export function CompanyUsers(): React.JSX.Element {
  return <PlaceholderView title={company.users} />;
}
