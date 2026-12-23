/**
 * Panel de error RFC 9457 (Doc 16 §3.4): título, detalle seguro en español y
 * correlationId visible y copiable. Jamás stack traces, SQL ni secretos (§17.1).
 */
import { useState } from 'react';
import { ApiError, correlationIdOf, describeApiError } from '../auth/problemDetails';
import { common } from '../i18n-es/messages';

export interface ErrorPanelProps {
  error: unknown;
  /** Acción de reintento opcional (TanStack Query). */
  onRetry?: () => void;
}

export function ErrorPanel({ error, onRetry }: ErrorPanelProps): React.JSX.Element {
  const [copied, setCopied] = useState(false);
  const message = describeApiError(error);
  const correlationId = correlationIdOf(error);
  const status = error instanceof ApiError ? error.status : null;

  const copyCorrelationId = async (): Promise<void> => {
    if (correlationId === null) {
      return;
    }
    try {
      await navigator.clipboard.writeText(correlationId);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      // El portapapeles puede no estar disponible; el id sigue visible.
    }
  };

  return (
    <section role="alert" aria-live="assertive" className="cmp-error-panel">
      <h2>{common.errorTitle}</h2>
      <p>{message}</p>
      {status === 429 ? <p>{common.retry}</p> : null}
      {correlationId !== null ? (
        <div className="cmp-error-correlation">
          <span>
            {common.correlationId}: <code>{correlationId}</code>
          </span>
          <button type="button" onClick={() => void copyCorrelationId()}>
            {copied ? 'Copiado' : common.copyCorrelationId}
          </button>
        </div>
      ) : null}
      {onRetry !== undefined ? (
        <button type="button" onClick={onRetry}>
          {common.retry}
        </button>
      ) : null}
    </section>
  );
}
