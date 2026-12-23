/**
 * Shell común de los dos portales (Doc 16 §2.2 y §2.3): barra superior con
 * contexto activo (empresa + rol) siempre visible, navegación del portal y
 * cierre de sesión. Los dos portales comparten este shell con menús distintos.
 */
import { NavLink, Outlet, useNavigate } from 'react-router-dom';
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

  const handleLogout = async (): Promise<void> => {
    await logout();
    void navigate('/login');
  };

  const handleSwitch = async (companyId: string): Promise<void> => {
    await switchContext(companyId);
    // El cambio de contexto invalida la caché de datos (Doc 16 §3.3 regla 3):
    // la recarga garantiza que ninguna vista muestre datos del contexto previo.
    window.location.reload();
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
        <main className="cmp-content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
