/**
 * SessionContext — estado de sesión en memoria (Doc 16 §2.1 y §3).
 * El Access Token vive solo en tokenStore (memoria); este contexto expone
 * el estado de sesión y las operaciones de autenticación a la SPA.
 */
import { createContext, useContext, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import type { AuthClient } from './authClient';
import {
  clearTokens,
  getAccessToken,
  hasAccessToken,
  setTokens
} from './tokenStore';

/** Rol estándar de administrador de plataforma (Doc 05, roles del sistema). */
export const PLATFORM_ADMIN_ROLE = 'CMP Admin Full';

/** Roles de plataforma (Portal de Plataforma, Doc 16 §2.3). */
const PLATFORM_ROLES = new Set(['CMP Admin Full', 'CMP Admin Operational', 'Privacy Administrator']);

/** Membresía activa del usuario (del token contextual y /auth/me). */
export interface Membership {
  companyId: string;
  companyName: string;
  role: string;
}

/** Estado de sesión visible para la UI (sin tokens; solo metadatos). */
export interface SessionState {
  /** true cuando hay un access token en memoria (sesión activa). */
  isAuthenticated: boolean;
  /** Empresa del contexto activo (null en sesión base sin contexto). */
  activeCompanyId: string | null;
  /** Rol del contexto activo. */
  activeRole: string | null;
  /** Membresías activas disponibles para selección/switch de contexto. */
  memberships: Membership[];
  /** Portal activo según el rol del contexto (Doc 16 §2.3). */
  portal: 'platform' | 'company' | null;
}

export interface SessionContextValue extends SessionState {
  /** Login con identificador y contraseña (Doc 04 §4.1). */
  login: (identifier: string, password: string) => Promise<void>;
  /** Selección de contexto de empresa tras el login (Doc 04 §4.2). */
  selectContext: (companyId: string) => Promise<void>;
  /** Cambio de contexto sin reautenticación (Doc 04 §4.2). */
  switchContext: (companyId: string) => Promise<void>;
  /** Cierre de sesión con revocación en el backend y limpieza total. */
  logout: () => Promise<void>;
  /** Renovación silenciosa del access token. */
  refresh: () => Promise<boolean>;
}

export const SessionContext = createContext<SessionContextValue | null>(null);

/** Hook de acceso a la sesión (lanza si se usa fuera del provider). */
export function useSession(): SessionContextValue {
  const value = useContext(SessionContext);
  if (value === null) {
    throw new Error('useSession debe usarse dentro de SessionProvider');
  }
  return value;
}

/** Respuesta de login del API (AuthTokensResponse + membresías si aplica). */
interface LoginResponse {
  accessToken: string;
  refreshToken?: string;
  expiresAtUtc: string;
  memberships?: Membership[];
}

/** Respuesta de selección/cambio de contexto (ContextTokenResponse). */
interface ContextTokenResponse {
  accessToken: string;
  expiresAtUtc: string;
}

/** Decodifica el payload de un JWT (sin verificar firma; solo lectura UI). */
function decodeJwtPayload(jwt: string): Record<string, unknown> {
  const payload = jwt.split('.')[1];
  if (payload === undefined) {
    return {};
  }
  try {
    const json = atob(payload.replace(/-/g, '+').replace(/_/g, '/'));
    return JSON.parse(json) as Record<string, unknown>;
  } catch {
    return {};
  }
}

/** Extrae el rol del token contextual (claim "role" o "roles[0]"). */
function roleFromToken(accessToken: string): string | null {
  const payload = decodeJwtPayload(accessToken);
  if (typeof payload['role'] === 'string') {
    return payload['role'];
  }
  const roles = payload['roles'];
  if (Array.isArray(roles) && typeof roles[0] === 'string') {
    return roles[0];
  }
  return null;
}

/** Determina el portal según el rol del contexto activo (Doc 16 §2.3). */
export function portalForRole(role: string | null): 'platform' | 'company' | null {
  if (role === null) {
    return null;
  }
  return PLATFORM_ROLES.has(role) ? 'platform' : 'company';
}

export interface SessionProviderProps {
  client: AuthClient;
  children: ReactNode;
}

/**
 * Provider de sesión: mantiene los metadatos de sesión en estado React y
 * los tokens en memoria (tokenStore). Al cambiar de contexto el host debe
 * invalidar la caché de TanStack Query (Doc 16 §3.3 regla 3).
 */
export function SessionProvider({ client, children }: SessionProviderProps): React.JSX.Element {
  const [isAuthenticated, setIsAuthenticated] = useState(hasAccessToken());
  // El rol se hidrata del token en memoria (p. ej. tras un refresh silencioso
  // que reemplaza el token fuera del ciclo de React).
  const [activeRole, setActiveRole] = useState<string | null>(() => {
    const existing = getAccessToken();
    return existing !== null ? roleFromToken(existing) : null;
  });
  const [memberships, setMemberships] = useState<Membership[]>([]);
  const [activeCompanyId, setActiveCompanyId] = useState<string | null>(null);
  const pendingCompanyId = useRef<string | null>(null);

  const applyContextToken = (accessToken: string, expiresAtUtc: string): void => {
    setTokens({ accessToken, expiresAtUtc });
    const role = roleFromToken(accessToken);
    setActiveRole(role);
    setIsAuthenticated(true);
    const payload = decodeJwtPayload(accessToken);
    const companyId = payload['company_id'];
    if (typeof companyId === 'string') {
      setActiveCompanyId(companyId);
    }
  };

  const login = async (identifier: string, password: string): Promise<void> => {
    const result = await client.post<LoginResponse>('/api/v1/auth/login', { identifier, password });
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    const loginMemberships = result.data.memberships ?? [];
    setMemberships(loginMemberships);
    // Con una sola membresía el contexto se emite directamente (Doc 16 §3.2 regla 1);
    // con varias, la UI muestra el selector y llama selectContext.
    if (loginMemberships.length === 1) {
      const only = loginMemberships[0];
      if (only !== undefined) {
        pendingCompanyId.current = only.companyId;
      }
    }
  };

  const selectContext = async (companyId: string): Promise<void> => {
    const result = await client.post<ContextTokenResponse>('/api/v1/auth/select-context', {
      companyId
    });
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    setActiveCompanyId(companyId);
  };

  const switchContext = async (companyId: string): Promise<void> => {
    const result = await client.post<ContextTokenResponse>('/api/v1/auth/switch-context', {
      companyId
    });
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    setActiveCompanyId(companyId);
  };

  const logout = async (): Promise<void> => {
    try {
      await client.post('/api/v1/auth/logout');
    } finally {
      clearTokens();
      setIsAuthenticated(false);
      setActiveRole(null);
      setActiveCompanyId(null);
      setMemberships([]);
    }
  };

  const refresh = async (): Promise<boolean> => client.refreshSilently();

  const value: SessionContextValue = {
    isAuthenticated,
    activeCompanyId,
    activeRole,
    memberships,
    portal: portalForRole(activeRole),
    login,
    selectContext,
    switchContext,
    logout,
    refresh
  };

  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}
