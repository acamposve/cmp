/**
 * Portal de Plataforma (Doc 16 §2.3): operaciones de CMP Admin y Privacy Admin.
 * W4-T5 entrega el layout y navegación; las vistas de negocio llegan en W4-T6.
 */
import { PortalLayout, type PortalNavItem } from '../shared/components/PortalLayout';
import { platform } from '../shared/i18n-es/messages';

/** Navegación del Portal de Plataforma (Doc 16 §2.3). */
const NAV_ITEMS: PortalNavItem[] = [
  { to: '/plataforma', label: platform.dashboard },
  { to: '/plataforma/empresas', label: platform.companies },
  { to: '/plataforma/productos', label: platform.products },
  { to: '/plataforma/suscripciones', label: platform.subscriptions },
  { to: '/plataforma/facturas', label: platform.invoices },
  { to: '/plataforma/integraciones', label: platform.integrations },
  { to: '/plataforma/auditoria', label: platform.audit },
  { to: '/plataforma/incidentes', label: platform.incidents },
  { to: '/plataforma/privacidad', label: platform.privacy }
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

export function PlatformLayout(): React.JSX.Element {
  return <PortalLayout portalName={platform.portalName} items={NAV_ITEMS} />;
}

export function PlatformDashboard(): React.JSX.Element {
  return <PlaceholderView title={platform.dashboard} />;
}

export function PlatformCompanies(): React.JSX.Element {
  return <PlaceholderView title={platform.companies} />;
}

export function PlatformProducts(): React.JSX.Element {
  return <PlaceholderView title={platform.products} />;
}

export function PlatformSubscriptions(): React.JSX.Element {
  return <PlaceholderView title={platform.subscriptions} />;
}

export function PlatformInvoices(): React.JSX.Element {
  return <PlaceholderView title={platform.invoices} />;
}

export function PlatformIntegrations(): React.JSX.Element {
  return <PlaceholderView title={platform.integrations} />;
}

export function PlatformAudit(): React.JSX.Element {
  return <PlaceholderView title={platform.audit} />;
}

export function PlatformIncidents(): React.JSX.Element {
  return <PlaceholderView title={platform.incidents} />;
}

export function PlatformPrivacy(): React.JSX.Element {
  return <PlaceholderView title={platform.privacy} />;
}
