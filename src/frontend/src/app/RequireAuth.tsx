/**
 * Guardas de ruta (Doc 16 §5.1 regla 3 y §2.3).
 * - RequireAuth: exige sesión activa (token en memoria); si no, redirige al login.
 * - RequirePortal: exige que el contexto activo corresponda al portal de la ruta;
 *   un Company Administrator jamás ve rutas de plataforma y viceversa.
 *   El acceso no autorizado redirige a una pantalla "Sin permisos" sin revelar
 *   la existencia de recursos.
 */
import { Navigate, useLocation } from 'react-router-dom';
import type { ReactNode } from 'react';
import { useSession } from '../shared/auth/sessionContext';

/** Ruta del login. */
export const LOGIN_PATH = '/login';

/** Pantalla "Sin permisos". */
export const FORBIDDEN_PATH = '/sin-permisos';

/** Estado de navegación que hace visible el aviso de permisos en el portal. */
const FORBIDDEN_STATE = { forbidden: true };

/** Exige sesión activa; sin sesión redirige a login preservando el destino. */
export function RequireAuth({ children }: { children: ReactNode }): React.JSX.Element {
  const { isAuthenticated } = useSession();
  const location = useLocation();

  if (!isAuthenticated) {
    const target = encodeURIComponent(
      `${location.pathname}${location.search}${location.hash}`
    );
    return <Navigate to={`${LOGIN_PATH}?retorno=${target}`} replace />;
  }
  return <>{children}</>;
}

export type PortalKind = 'platform' | 'company';

/** Exige que el portal del contexto activo coincida con el portal de la ruta. */
export function RequirePortal({
  portal,
  children
}: {
  portal: PortalKind;
  children: ReactNode;
}): React.JSX.Element {
  const { isAuthenticated, portal: activePortal } = useSession();
  const location = useLocation();

  if (!isAuthenticated) {
    const target = encodeURIComponent(
      `${location.pathname}${location.search}${location.hash}`
    );
    return <Navigate to={`${LOGIN_PATH}?retorno=${target}`} replace />;
  }
  if (activePortal !== portal) {
    // Aislamiento visual por rol (Doc 16 §2.3 regla 1): redirección al portal
    // propio con el aviso "Sin permisos"; jamás se revela la existencia de
    // rutas ajenas.
    if (activePortal === 'platform') {
      return <Navigate to="/plataforma" replace state={FORBIDDEN_STATE} />;
    }
    if (activePortal === 'company') {
      return <Navigate to="/empresa" replace state={FORBIDDEN_STATE} />;
    }
    return <Navigate to={FORBIDDEN_PATH} replace />;
  }
  return <>{children}</>;
}
