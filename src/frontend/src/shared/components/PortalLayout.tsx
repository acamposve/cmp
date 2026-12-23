/**
 * Shell común de los dos portales (Doc 16 §2.2 y §2.3): barra superior con
 * contexto activo (empresa + rol) siempre visible, navegación del portal y
 * cierre de sesión. Los dos portales comparten este shell con menús distintos.
 */
import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { StepUpMfaDialog } from '../auth/MfaDialogs';
import { describeApiError, hasProblemCode } from '../auth/problemDetails';
import { useSession } from '../auth/sessionContext';
import { common } from '../i18n-es/messages';

export interface PortalNavItem {
  to: string;
  label: string;
}

export interface PortalLayoutProps {
  /** Nombre del portal ("Portal de Plataforma" / "Portal de Empresa"). */
  portalName: string;
  /** Navegación del portal (rutas internas del portal). */
  items: PortalNavItem[];
}

/**
 * Layout compartido de portal. El contexto activo (empresa + rol) permanece
 * visible en la barra superior (Doc 16 §3.3 regla 4).
 */
export function PortalLayout({ portalName, items }: PortalLayoutProps): React.JSX.Element {
  const { activeRole, activeCompanyId, memberships, switchContext, logout } = useSession();
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  /** Empresa cuyo cambio espera un step-up MFA (Doc 16 §3.3). */
  const [stepUpCompanyId, setStepUpCompanyId] = useState<string | null>(null);
  const [switchError, setSwitchError] = useState<string | null>(null);
  const forbidden = (location.state as { forbidden?: boolean } | null)?.forbidden === true;

  const handleLogout = async (): Promise<void> => {
    await logout();
    // Ningún dato de la sesión cerrada debe sobrevivir en la caché.
    queryClient.clear();
    void navigate('/login');
  };

  const handleSwitch = async (companyId: string): Promise<void> => {
    setSwitchError(null);
    setStepUpCompanyId(null);
    try {
      await switchContext(companyId);
    } catch (error) {
      // La empresa destino exige un nivel de MFA superior (Doc 04 §3.2).
      if (hasProblemCode(error, 'mfa_step_up_required')) {
        setStepUpCompanyId(companyId);
      } else {
        setSwitchError(describeApiError(error));
      }
      return;
    }
    // El cambio de contexto vacía la caché de datos (Doc 16 §3.3 regla 3) para
    // que ninguna vista muestre datos de la empresa anterior. No se recarga la
    // página: el Access Token vive solo en memoria y se perdería.
    queryClient.clear();
    void navigate('/empresa');
  };

  return (
    <div className="cmp-portal">
      <header className="cmp-topbar">
        <span className="cmp-brand">{common.appName}</span>
        <span className="cmp-portal-name">{portalName}</span>
        <span className="cmp-context">
          {activeCompanyId !== null ? <span>{activeCompanyId}</span> : null}
          {activeRole !== null ? <span className="cmp-role">{activeRole}</span> : null}
        </span>
        {memberships.length > 1 ? (
          <select
            aria-label={common.switchCompany}
            value={activeCompanyId ?? ''}
            onChange={(event) => void handleSwitch(event.target.value)}
          >
            {memberships.map((membership) => (
              <option key={membership.membershipId} value={membership.companyId}>
                {membership.role} — {membership.companyId}
              </option>
            ))}
          </select>
        ) : null}
        <button type="button" onClick={() => void handleLogout()}>
          {common.logout}
        </button>
      </header>
      {forbidden ? <p role="alert">{common.permissionsMessage}</p> : null}
      {switchError !== null ? <p role="alert">{switchError}</p> : null}
      <StepUpMfaDialog
        open={stepUpCompanyId !== null}
        onVerified={() => {
          if (stepUpCompanyId !== null) {
            void handleSwitch(stepUpCompanyId);
          }
        }}
        onCancel={() => setStepUpCompanyId(null)}
      />
      <div className="cmp-body">
        <nav aria-label={portalName} className="cmp-nav">
          <ul>
            {items.map((item) => (
              <li key={item.to}>
                <NavLink to={item.to}>{item.label}</NavLink>
              </li>
            ))}
          </ul>
        </nav>
        <main className="cmp-content" key={activeCompanyId}>
          <Outlet />
        </main>
      </div>
    </div>
  );
}
