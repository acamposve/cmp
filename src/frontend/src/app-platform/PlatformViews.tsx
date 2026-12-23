/**
 * Portal de Plataforma (Doc 16 §2.3): operaciones de CMP Admin y Privacy Admin.
 * Vistas de negocio W4-T6: dashboard (contadores enteros), empresas, facturas
 * (cero importes), auditoría, incidentes y privacidad.
 */
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { PortalLayout, type PortalNavItem } from '../shared/components/PortalLayout';
import { ResourceList } from '../shared/components/ResourceList';
import { ErrorPanel } from '../shared/components/ErrorPanel';
import type { AuthClient } from '../shared/auth/authClient';
import { formatDate, formatNumber } from '../shared/formatting/formatters';
import { StepUpMfaDialog } from '../shared/auth/MfaDialogs';
import { PLATFORM_ADMIN_ROLE, useSession } from '../shared/auth/sessionContext';
import type { components } from '../shared/api/schema';
import { platform, common, company, dashboardCounters, selfService, voidInvoice } from '../shared/i18n-es/messages';

type Invoice = components['schemas']['InvoiceSummary'];
type Company = components['schemas']['CompanyResponse'];
type AuditEntry = components['schemas']['AuditEntry'];
type Incident = components['schemas']['SecurityIncidentResponse'];
type DataSubjectRequest = components['schemas']['DataSubjectRequestResponse'];

/** Clave de caché del listado de facturas (se invalida al anular). */
const PLATFORM_INVOICES_KEY = 'platform-invoices';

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
  { to: '/plataforma/privacidad', label: platform.privacy },
  { to: '/plataforma/mis-sesiones', label: company.mySessions },
  { to: '/plataforma/mi-privacidad', label: selfService.privacyTitle }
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
            <span className="cmp-kpi-label">{dashboardCounters[key] ?? key}</span>
            <span className="cmp-kpi-value">{formatNumber(value, 0)}</span>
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
      <ResourceList<Company>
        client={client}
        path="/api/v1/companies"
        queryKey="platform-companies"
        rowKey={(row) => row.id}
        columns={[
          { key: 'legalName', label: 'Nombre' },
          { key: 'status', label: 'Estado' },
          { key: 'registeredAtUtc', label: 'Alta', render: (row) => formatDate(row.registeredAtUtc) }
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
  const { activeRole } = useSession();
  const [voiding, setVoiding] = useState<Invoice | null>(null);
  // La anulación es exclusiva de CMP Admin Full (Doc 08 §2.3); los roles de
  // plataforma no tienen membresía de la que leer permisos efectivos.
  const canVoid = activeRole === PLATFORM_ADMIN_ROLE;

  return (
    <section>
      <h1>{platform.invoices}</h1>
      <p>Contadores y estados; los importes no se exponen en el portal de plataforma (constitution §2.2).</p>
      <ResourceList<Invoice>
        client={client}
        path="/api/v1/billing-documents"
        queryKey={PLATFORM_INVOICES_KEY}
        rowKey={(row) => row.id}
        columns={[
          { key: 'externalDocumentRef', label: 'Número' },
          { key: 'status', label: 'Estado' },
          { key: 'issuedAt', label: 'Emisión', render: (row) => formatDate(row.issuedAt) },
          {
            key: 'actions',
            label: 'Acciones',
            render: (row) =>
              canVoid && row.status !== 'Anulada' ? (
                <button type="button" onClick={() => setVoiding(row)}>
                  {voidInvoice.action}
                </button>
              ) : null
          }
        ]}
      />
      {voiding !== null ? (
        <VoidInvoiceDialog key={voiding.id} client={client} invoice={voiding} onClose={() => setVoiding(null)} />
      ) : null}
    </section>
  );
}

/**
 * Anulación de factura (Doc 08 §2.3): motivo obligatorio y, si la factura está
 * pagada, step-up MFA antes de invocar el endpoint (Doc 16 §3.3).
 */
function VoidInvoiceDialog({
  client,
  invoice,
  onClose
}: BusinessViewProps & { invoice: Invoice; onClose: () => void }): React.JSX.Element {
  const queryClient = useQueryClient();
  const [reason, setReason] = useState('');
  const [stepUpOpen, setStepUpOpen] = useState(false);
  const isPaid = invoice.status === 'Paid';

  const voidMutation = useMutation({
    mutationFn: async () =>
      client.post(`/api/v1/billing-documents/${invoice.id}/void`, {
        reason,
        specialAdministrativeConfirmation: isPaid
      }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: [PLATFORM_INVOICES_KEY] });
      onClose();
    }
  });

  if (stepUpOpen) {
    return (
      <StepUpMfaDialog
        open
        onVerified={() => {
          setStepUpOpen(false);
          voidMutation.mutate();
        }}
        onCancel={onClose}
      />
    );
  }

  return (
    <div role="dialog" aria-modal="true" aria-label={voidInvoice.title}>
      <h2>
        {voidInvoice.title} {invoice.externalDocumentRef}
      </h2>
      {voidMutation.error !== null ? <ErrorPanel error={voidMutation.error} /> : null}
      <form
        onSubmit={(event) => {
          event.preventDefault();
          if (isPaid) {
            setStepUpOpen(true);
          } else {
            voidMutation.mutate();
          }
        }}
      >
        <label>
          {voidInvoice.reason}
          <input type="text" required value={reason} onChange={(event) => setReason(event.target.value)} />
        </label>
        <button type="submit" disabled={voidMutation.isPending}>
          {voidInvoice.submit}
        </button>
        <button type="button" onClick={onClose}>
          {common.cancel}
        </button>
      </form>
    </div>
  );
}

/** Auditoría (Doc 11): cola de entradas con correlación. */
export function PlatformAudit({ client }: BusinessViewProps): React.JSX.Element {
  return (
    <section>
      <h1>{platform.audit}</h1>
      <ResourceList<AuditEntry>
        client={client}
        path="/api/v1/audit/entries"
        queryKey="platform-audit"
        rowKey={(row) => row.id}
        columns={[
          { key: 'occurredAt', label: 'Fecha', render: (row) => formatDate(row.occurredAt) },
          { key: 'operation', label: 'Operación' },
          { key: 'actorId', label: 'Actor' },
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
      <ResourceList<Incident>
        client={client}
        path="/api/v1/security-incidents"
        queryKey="platform-incidents"
        rowKey={(row) => row.id}
        columns={[
          { key: 'title', label: 'Título' },
          { key: 'severity', label: 'Severidad' },
          { key: 'status', label: 'Estado' },
          { key: 'detectedAt', label: 'Detección', render: (row) => formatDate(row.detectedAt) }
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
      <ResourceList<DataSubjectRequest>
        client={client}
        path="/api/v1/privacy/requests"
        queryKey="platform-privacy-dsr"
        rowKey={(row) => row.requestId}
        columns={[
          { key: 'requestType', label: 'Tipo de solicitud' },
          { key: 'status', label: 'Estado' },
          { key: 'submittedAt', label: 'Recibida', render: (row) => formatDate(row.submittedAt) }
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
