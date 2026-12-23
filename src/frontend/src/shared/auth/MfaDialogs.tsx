/**
 * Diálogos MFA (Doc 16 §3.2-3.3): desafío de login y step-up para operaciones
 * críticas (Doc 16 §3.3: anulación de facturas pagadas, borrado físico,
 * acciones críticas de seguridad/privacidad).
 */
import { useState } from 'react';
import { useSession } from './sessionContext';
import { describeApiError } from './problemDetails';
import { auth, common } from '../i18n-es/messages';

/** Etiquetas en español de los factores MFA (Doc 04 §3.1). */
const FACTOR_LABELS: Record<string, string> = {
  Totp: 'Código de aplicación autenticadora (TOTP)',
  WebAuthn: 'Llave de seguridad (WebAuthn)',
  EmailCode: 'Código enviado por correo electrónico'
};

/** Panel del desafío MFA tras el login (Doc 16 §3.2). */
export function MfaChallengeView({
  challengeType,
  onVerified,
  onCancel
}: {
  challengeType: string | null;
  onVerified: () => void;
  onCancel: () => void;
}): React.JSX.Element {
  const { verifyMfa } = useSession();
  const [code, setCode] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      await verifyMfa(challengeType ?? 'Totp', code);
      onVerified();
    } catch (err) {
      setError(describeApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <main className="cmp-mfa">
      <h1>{auth.mfaTitle}</h1>
      <p>{auth.mfaMessage}</p>
      <form onSubmit={(event) => void handleSubmit(event)}>
        <label>
          {FACTOR_LABELS[challengeType ?? ''] ?? auth.mfaCodeLabel}
          <input
            type="text"
            name="mfaCode"
            inputMode="numeric"
            autoComplete="one-time-code"
            required
            value={code}
            onChange={(e) => setCode(e.target.value)}
          />
        </label>
        {error !== null ? (
          <p role="alert" className="cmp-error">
            {error}
          </p>
        ) : null}
        <button type="submit" disabled={submitting}>
          {submitting ? common.loading : auth.mfaVerifyButton}
        </button>
        <button type="button" onClick={onCancel}>
          {common.cancel}
        </button>
      </form>
    </main>
  );
}

/**
 * Enrolamiento TOTP guiado (Doc 16 §3.2 regla 2): el contexto exige MFA y no
 * hay factor inscrito. Usa el token restringido mfa_enrollment; no hay sesión
 * hasta volver a iniciarla con el factor nuevo.
 */
export function MfaEnrollmentView({
  enrollmentToken,
  onEnrolled
}: {
  enrollmentToken: string;
  onEnrolled: () => void;
}): React.JSX.Element {
  const { enrollTotp } = useSession();
  const [secret, setSecret] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const run = async (totpCode?: string): Promise<void> => {
    setSubmitting(true);
    setError(null);
    try {
      const result = await enrollTotp(enrollmentToken, totpCode);
      if (result.enrolled) {
        onEnrolled();
      } else {
        setSecret(result.totpSecretBase32 ?? null);
      }
    } catch (err) {
      setError(describeApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <main className="cmp-mfa-enrollment">
      <h1>{auth.mfaEnrollmentTitle}</h1>
      <p>{auth.mfaEnrollmentMessage}</p>
      {error !== null ? (
        <p role="alert" className="cmp-error">
          {error}
        </p>
      ) : null}
      {secret === null ? (
        <button type="button" disabled={submitting} onClick={() => void run()}>
          {auth.mfaEnrollmentStart}
        </button>
      ) : (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void run(code);
          }}
        >
          <p>
            {auth.mfaEnrollmentSecret}: <code>{secret}</code>
          </p>
          <label>
            {auth.mfaCodeLabel}
            <input
              type="text"
              inputMode="numeric"
              autoComplete="one-time-code"
              required
              value={code}
              onChange={(e) => setCode(e.target.value)}
            />
          </label>
          <button type="submit" disabled={submitting}>
            {auth.mfaEnrollmentConfirm}
          </button>
        </form>
      )}
    </main>
  );
}

/** Diálogo de step-up MFA para operaciones críticas (Doc 16 §3.3). */
export function StepUpMfaDialog({
  open,
  onVerified,
  onCancel
}: {
  open: boolean;
  onVerified: () => void;
  onCancel: () => void;
}): React.JSX.Element | null {
  const { stepUp } = useSession();
  const [code, setCode] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (!open) {
    return null;
  }

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      // El step-up reutiliza el endpoint de verificación MFA de la sesión
      // (factor TOTP) — Doc 16 §3.3 regla 2.
      await stepUp(code);
      setCode('');
      onVerified();
    } catch (err) {
      setError(describeApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div role="dialog" aria-modal="true" aria-label={auth.stepUpTitle} className="cmp-stepup">
      <h2>{auth.stepUpTitle}</h2>
      <p>{auth.stepUpMessage}</p>
      <form onSubmit={(event) => void handleSubmit(event)}>
        <label>
          {auth.mfaCodeLabel}
          <input
            type="text"
            inputMode="numeric"
            autoComplete="one-time-code"
            required
            value={code}
            onChange={(e) => setCode(e.target.value)}
          />
        </label>
        {error !== null ? (
          <p role="alert" className="cmp-error">
            {error}
          </p>
        ) : null}
        <button type="submit" disabled={submitting}>
          {auth.stepUpConfirm}
        </button>
        <button type="button" onClick={onCancel}>
          {common.cancel}
        </button>
      </form>
    </div>
  );
}
