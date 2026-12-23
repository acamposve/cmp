/**
 * Flujo de login (Doc 16 §3.2): credenciales → desafío MFA (si aplica) →
 * selección de empresa si hay múltiples membresías → portal según roles.
 */
import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useSession } from '../shared/auth/sessionContext';
import type { LoginOutcome } from '../shared/auth/sessionContext';
import { MfaChallengeView } from '../shared/auth/MfaDialogs';
import { describeApiError } from '../shared/auth/problemDetails';
import { auth, common } from '../shared/i18n-es/messages';

export function LoginView(): React.JSX.Element {
  const { login, selectContext, memberships, isAuthenticated, portal } = useSession();
  const navigate = useNavigate();
  const [identifier, setIdentifier] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [mfaChallenge, setMfaChallenge] = useState<string | null>(null);
  const [enrollmentRequired, setEnrollmentRequired] = useState(false);

  // Ya autenticado con contexto: al portal correspondiente.
  if (isAuthenticated && portal !== null) {
    void navigate(portal === 'platform' ? '/plataforma' : '/empresa');
  }

  const handleLoginOutcome = async (outcome: LoginOutcome): Promise<void> => {
    if (outcome.kind === 'mfa-required') {
      setMfaChallenge(outcome.challengeType);
      return;
    }
    if (outcome.kind === 'mfa-enrollment-required') {
      setEnrollmentRequired(true);
      return;
    }
    // Autenticado: con una sola membresía el contexto se emite directamente
    // (Doc 16 §3.2 regla 1); con varias, el selector decide.
    if (memberships.length === 1) {
      const only = memberships[0];
      if (only !== undefined) {
        await selectContext(only.companyId);
      }
    }
    void navigate(portal === 'platform' ? '/plataforma' : '/empresa');
  };

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      const outcome = await login(identifier, password);
      await handleLoginOutcome(outcome);
    } catch (err) {
      setError(describeApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  // Desafío MFA pendiente: panel de verificación (Doc 16 §3.2).
  if (mfaChallenge !== null) {
    return (
      <MfaChallengeView
        challengeType={mfaChallenge}
        onVerified={() => {
          setMfaChallenge(null);
          void navigate('/seleccionar-empresa');
        }}
        onCancel={() => setMfaChallenge(null)}
      />
    );
  }

  // El contexto exige MFA fuerte no enrolado (Doc 04 §3.1): aviso en español.
  if (enrollmentRequired) {
    return (
      <main className="cmp-mfa-enrollment">
        <h1>{auth.mfaTitle}</h1>
        <p>{auth.mfaEnrollmentMessage}</p>
      </main>
    );
  }

  return (
    <main className="cmp-login">
      <h1>{auth.loginTitle}</h1>
      <form onSubmit={(event) => void handleSubmit(event)}>
        <label>
          {auth.identifierLabel}
          <input
            type="text"
            name="identifier"
            autoComplete="username"
            required
            value={identifier}
            onChange={(e) => setIdentifier(e.target.value)}
          />
        </label>
        <label>
          {auth.passwordLabel}
          <input
            type="password"
            name="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </label>
        {error !== null ? (
          <p role="alert" className="cmp-error">
            {error}
          </p>
        ) : null}
        <button type="submit" disabled={submitting}>
          {submitting ? auth.loggingIn : auth.loginButton}
        </button>
      </form>
    </main>
  );
}

/** Selector de empresa tras el login con múltiples membresías (Doc 16 §3.2). */
export function SelectCompanyView(): React.JSX.Element {
  const { memberships, selectContext } = useSession();
  const navigate = useNavigate();
  const [error, setError] = useState<string | null>(null);

  const handleSelect = async (companyId: string): Promise<void> => {
    try {
      await selectContext(companyId);
      void navigate('/empresa');
    } catch (err) {
      setError(describeApiError(err));
    }
  };

  return (
    <main className="cmp-select-company">
      <h1>{auth.selectCompanyTitle}</h1>
      <p>{auth.selectCompanyMessage}</p>
      {error !== null ? (
        <p role="alert" className="cmp-error">
          {error}
        </p>
      ) : null}
      <ul>
        {memberships.map((membership) => (
          <li key={membership.membershipId}>
            <button
              type="button"
              onClick={() => void handleSelect(membership.companyId)}
            >
              {membership.role} — {membership.companyId}
            </button>
          </li>
        ))}
      </ul>
    </main>
  );
}

/** Pantalla "Sin permisos" (Doc 16 §5.1 regla 3): sin revelar recursos. */
export function ForbiddenView(): React.JSX.Element {
  return (
    <main className="cmp-forbidden">
      <h1>{common.permissionsTitle}</h1>
      <p>{common.permissionsMessage}</p>
    </main>
  );
}
