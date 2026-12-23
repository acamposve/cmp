/**
 * Autoservicio del usuario (Doc 16 §2.3 regla 4): sesiones activas (§6.6) y
 * privacidad (consentimientos y solicitudes propias, Doc 13 §3.1). Compartido
 * por los dos portales.
 */
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { AuthClient } from '../auth/authClient';
import { useSession } from '../auth/sessionContext';
import type { components } from '../api/schema';
import { formatDate, formatDateTime } from '../formatting/formatters';
import { common, company, selfService } from '../i18n-es/messages';
import { ErrorPanel } from './ErrorPanel';
import { ResourceList } from './ResourceList';

type SessionInfo = components['schemas']['SessionInfo'];
type Consent = components['schemas']['ConsentResponse'];
type DataSubjectRequest = components['schemas']['DataSubjectRequestResponse'];

const REQUESTS_KEY = 'my-privacy-requests';

/** Sesiones activas propias con cierre individual o de todas las demás. */
export function MySessionsView({ client }: { client: AuthClient }): React.JSX.Element {
  const { userId, sessionId } = useSession();
  const queryClient = useQueryClient();
  const queryKey = ['my-sessions', userId];

  const { data, isLoading, error, refetch } = useQuery({
    queryKey,
    enabled: userId !== null,
    queryFn: async () =>
      (await client.get<SessionInfo[]>(`/api/v1/sessions?userId=${encodeURIComponent(userId ?? '')}`)).data
  });

  const revoke = useMutation({
    mutationFn: async (ids: string[]) => {
      for (const id of ids) {
        await client.delete(`/api/v1/sessions/${id}`);
      }
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey })
  });

  const sessions = (data ?? []).filter((session) => session.isActive);
  const others = sessions.filter((session) => session.sessionId !== sessionId);

  return (
    <section>
      <h1>{company.mySessions}</h1>
      {isLoading ? <p role="status">{common.loading}</p> : null}
      {error !== null ? <ErrorPanel error={error} onRetry={() => void refetch()} /> : null}
      {revoke.error !== null ? <ErrorPanel error={revoke.error} /> : null}
      <table className="cmp-resource-list">
        <thead>
          <tr>
            <th>{selfService.startedAt}</th>
            <th>{selfService.actions}</th>
          </tr>
        </thead>
        <tbody>
          {sessions.map((session) => (
            <tr key={session.sessionId}>
              <td>{formatDateTime(session.startedAtUtc)}</td>
              <td>
                {session.sessionId === sessionId ? (
                  selfService.currentSession
                ) : (
                  <button type="button" disabled={revoke.isPending} onClick={() => revoke.mutate([session.sessionId])}>
                    {selfService.closeSession}
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {others.length > 0 ? (
        <button
          type="button"
          disabled={revoke.isPending}
          onClick={() => revoke.mutate(others.map((session) => session.sessionId))}
        >
          {selfService.closeOtherSessions}
        </button>
      ) : null}
    </section>
  );
}

/** Consentimientos y solicitudes de privacidad propias (Doc 13 §3.1). */
export function MyPrivacyView({ client }: { client: AuthClient }): React.JSX.Element {
  const queryClient = useQueryClient();
  const [submitted, setSubmitted] = useState(false);

  const submitAccess = useMutation({
    mutationFn: async () => client.post<DataSubjectRequest>('/api/v1/privacy/requests', { requestType: 'Access' }),
    onSuccess: async () => {
      setSubmitted(true);
      await queryClient.invalidateQueries({ queryKey: [REQUESTS_KEY] });
    }
  });

  return (
    <section>
      <h1>{selfService.privacyTitle}</h1>
      <h2>{company.myConsents}</h2>
      <ResourceList<Consent>
        client={client}
        path="/api/v1/privacy/consents"
        queryKey="my-consents"
        rowKey={(row) => row.consentId}
        columns={[
          { key: 'purpose', label: selfService.purpose },
          { key: 'textVersion', label: selfService.textVersion },
          { key: 'status', label: selfService.status },
          { key: 'grantedAt', label: selfService.grantedAt, render: (row) => formatDate(row.grantedAt) }
        ]}
      />
      <h2>{company.privacyRequests}</h2>
      <button type="button" disabled={submitAccess.isPending} onClick={() => submitAccess.mutate()}>
        {selfService.requestAccess}
      </button>
      {submitted ? <p role="status">{selfService.requestSubmitted}</p> : null}
      {submitAccess.error !== null ? <ErrorPanel error={submitAccess.error} /> : null}
      <ResourceList<DataSubjectRequest>
        client={client}
        path="/api/v1/privacy/requests"
        queryKey={REQUESTS_KEY}
        rowKey={(row) => row.requestId}
        columns={[
          { key: 'requestType', label: selfService.requestType },
          { key: 'status', label: selfService.status },
          { key: 'submittedAt', label: selfService.submittedAt, render: (row) => formatDate(row.submittedAt) },
          { key: 'dueAt', label: selfService.dueAt, render: (row) => formatDate(row.dueAt) }
        ]}
      />
    </section>
  );
}
