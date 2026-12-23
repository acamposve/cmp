/**
 * Portal de Plataforma (Doc 16 §2.3): operaciones de CMP Admin y Privacy Admin.
 * Vistas de negocio W4-T6: dashboard (contadores enteros), empresas, facturas
 * (cero importes), auditoría, incidentes y privacidad.
 */
import { useQuery } from '@tanstack/react-query';
import { PortalLayout, type PortalNavItem } from '../shared/components/PortalLayout';
import { ResourceList } from '../shared/components/ResourceList';
import { ErrorPanel } from '../shared/components/ErrorPanel';
import type { AuthClient } from '../shared/auth/authClient';
import { formatDate, formatNumber } from '../shared/formatting/formatters';
import { platform, common } from '../shared/i18n-es/messages';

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

export { type PortalNavItem } from '../shared/components/PortalLayout';

/** Props comunes de las vistas de negocio (cliente HTTP de sesión). */
export interface BusinessViewProps {
  client: AuthClient;
}

/** Layout del Portal de Plataforma con su navegación. */
export function PlatformLayout(): React.JSX.Element {
  return <PortalLayout portalName={platform.portalName} items={NAV_ITEMS} />;
}

/** Dashboard del Portal de Plataforma: contadores enteros del backend. */
export function PlatformDashboard({ client }: BusinessViewProps): React.JSX.Element {
  const { data, isLoading, error, refetch } = useDashboardCounters(client);

  if (isLoading) {
    return (
      <section role="status">
        <h1>{platform.dashboard}</h1>
        <p>{common.loading}</p>
      </section>
    );
  }
  if (error !== null) {
    return (
      <section>
        <h1>{platform.dashboard}</h1>
        <ErrorPanel error={error} onRetry={() => void refetch()} />
      </section>
    );
  }

  const counters = data ?? {};
  return (
    <section>
      <h1>{platform.dashboard}</h1>
      <ul className="cmp-kpi-grid">
        {Object.entries(counters).map(([key, value]) => (
          <li key={key}>
            <span className="cmp-kpi-label">{key}</span>
            <span className="cmp-kpi-value">{formatNumber(value)}</span>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Empresas (Doc 16 §5.2): estado y módulos, sin importes. */
export function PlatformCompanies({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.companies}</h1>
      <ResourceList
        client={client}
        path="/api/v1/companies"
        queryKey="platform-companies"
        rowKey={(row: { id: string }) => row.id}
        columns={[
          { key: 'name', label: 'Nombre' },
          { key: 'status', label: 'Estado' },
          { key: 'createdAt', label: 'Alta', render: (row) => formatDate((row as { createdAt?: string }).createdAt ?? '') }
        ]}
      />
    </section>
  );
}

/**
 * Facturas del Portal de Plataforma (constitution §2.2): SOLO contadores y
 * estados — jamás importes ni saldos en la UI administrativa.
 */
export function PlatformInvoices({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.invoices}</h1>
      <p>Contadores y estados; los importes no se exponen en el portal de plataforma (constitution §2.2).</p>
      <ResourceList
        client={client}
        path="/api/v1/billing/invoices"
        queryKey="platform-invoices"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'invoiceNumber', label: 'Número' },
          { key: 'status', label: 'Estado' },
          { key: 'issuedAtUtc', label: 'Emisión', render: (row) => formatDate((row as { issuedAtUtc?: string }).issuedAtUtc ?? '') }
        ]}
      />
    </section>
  );
}

/** Auditoría (Doc 11): cola de entradas con correlación. */
export function PlatformAudit({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.audit}</h1>
      <ResourceList
        client={client}
        path="/api/v1/audit/entries"
        queryKey="platform-audit"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'occurredAtUtc', label: 'Fecha', render: (row) => formatDate((row as { occurredAtUtc?: string }).occurredAtUtc ?? '') },
          { key: 'operation', label: 'Operación' },
          { key: 'actorUserId', label: 'Actor' },
          { key: 'correlationId', label: 'Correlación' }
        ]}
      />
    </section>
  );
}

/** Incidentes de seguridad (Doc 14 §5.2). */
export function PlatformIncidents({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.incidents}</h1>
      <ResourceList
        client={client}
        path="/api/v1/security-incidents"
        queryKey="platform-incidents"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'title', label: 'Título' },
          { key: 'severity', label: 'Severidad' },
          { key: 'status', label: 'Estado' },
          { key: 'openedAtUtc', label: 'Apertura', render: (row) => formatDate((row as { openedAtUtc?: string }).openedAtUtc ?? '') }
        ]}
      />
    </section>
  );
}

/** Privacidad: consentimientos, solicitudes ARCO/DSR y legal holds (Doc 13). */
export function PlatformPrivacy({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.privacy}</h1>
      <ResourceList
        client={client}
        path="/api/v1/privacy/data-subject-requests"
        queryKey="platform-privacy-dsr"
        rowKey={(row) => String((row as { id?: string }).id ?? '')}
        columns={[
          { key: 'requestType', label: 'Tipo de solicitud' },
          { key: 'status', label: 'Estado' },
          { key: 'submittedAtUtc', label: 'Recibida', render: (row) => formatDate((row as { submittedAtUtc?: string }).submittedAtUtc ?? '') }
        ]}
      />
    </section>
  );
}

/** Placeholder de vistas pendientes de W4-T7 (productos, suscripciones, integraciones). */
export function PendingView({ title }: { title: string }): React.JSX.Element {
  return (
    <section>
      <h1>{title}</h1>
      <p>Disponible en la siguiente entrega.</p>
    </section>
  );
}

// ---- Hooks de datos (TanStack Query) ----

function useDashboardCounters(client: AuthClient): {
  data: Record<string, number> | undefined;
  isLoading: boolean;
  error: unknown;
  refetch: () => void;
} {
  return useQuery({
    queryKey: ['administration-dashboard'],
    queryFn: async () => {
      const result = await client.get<Record<string, number>>('/api/v1/administration/dashboard');
      return result.data;
    }
  });
}
