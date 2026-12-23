/**
 * SessionContext — estado de sesión en memoria (Doc 16 §2.1 y §3).
 * El Access Token vive solo en tokenStore (memoria); este contexto expone
 * el estado de sesión y las operaciones de autenticación a la SPA.
 * Alineado con el contrato 1.17.0: LoginResponse con sessionId, mfaRequired
 * y memberships[]; select/switch-context exigen sessionId.
 */
import { createContext, useContext, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import type { AuthClient } from './authClient';
import { decodeJwtPayload } from './jwt';
import { clearSessionMetadata, readSessionMetadata, saveSessionMetadata } from './sessionMetadata';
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

/** Membresía activa del usuario (MembershipOption del login, Doc 04 §4.2). */
export interface Membership {
  companyId: string;
  membershipId: string;
  role: string;
}

/** Estado de sesión visible para la UI (sin tokens; solo metadatos). */
export interface SessionState {
  /** true cuando hay un access token en memoria (sesión activa). */
  isAuthenticated: boolean;
  /** Identificador de la sesión abierta (MFA, select/switch-context, logout). */
  sessionId: string | null;
  /** Empresa del contexto activo (null en sesión base sin contexto). */
  activeCompanyId: string | null;
  /** Membresía activa del contexto (para permisos efectivos, Doc 05 §5.3). */
  activeMembershipId: string | null;
  /** Rol del contexto activo. */
  activeRole: string | null;
  /** Membresías activas disponibles para selección/switch de contexto. */
  memberships: Membership[];
  /** Portal activo según el rol del contexto (Doc 16 §2.3). */
  portal: 'platform' | 'company' | null;
}

export interface SessionContextValue extends SessionState {
  /**
   * Login con identificador y contraseña (Doc 04 §4.1). Puede requerir un
   * desafío MFA (mfaRequired) antes de emitir tokens.
   */
  login: (identifier: string, password: string) => Promise<LoginOutcome>;
  /** Verificación del desafío MFA del login (Doc 04 §6.4). */
  verifyMfa: (factorType: string, code: string) => Promise<void>;
  /** Step-up MFA de la sesión activa (Doc 16 §3.3); conserva el contexto. */
  stepUp: (code: string) => Promise<void>;
  /** Inscripción TOTP: sin código devuelve la semilla; con código la confirma. */
  enrollTotp: (enrollmentToken: string, totpCode?: string) => Promise<TotpEnrollment>;
  /** Usuario autenticado (claim "sub"), para el autoservicio de sesiones. */
  userId: string | null;
  /** Selección de contexto de empresa tras el login (Doc 04 §4.2). */
  selectContext: (companyId: string) => Promise<void>;
  /** Cambio de contexto sin reautenticación (Doc 04 §4.2). */
  switchContext: (companyId: string) => Promise<void>;
  /** Cierre de sesión con revocación en el backend y limpieza total. */
  logout: () => Promise<void>;
  /** Renovación silenciosa del access token. */
  refresh: () => Promise<boolean>;
}

/** Resultado del login: sesión lista o desafío MFA pendiente. */
export type LoginOutcome =
  | { kind: 'authenticated'; memberships: Membership[] }
  | { kind: 'mfa-required'; challengeType: string | null }
  | { kind: 'mfa-enrollment-required'; enrollmentToken: string };

/** Respuesta de inscripción de factor (EnrollMfaResponse, Doc 04 §3.1). */
export interface TotpEnrollment {
  totpSecretBase32?: string | null;
  enrolled: boolean;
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

/** Respuesta de login del API (LoginResponse, Doc 04 §4.1). */
interface LoginResponse {
  sessionId: string;
  accessToken?: string;
  refreshToken?: string;
  expiresAtUtc?: string;
  mfaRequired: boolean;
  mfaChallengeType?: string;
  mfaEnrollmentToken?: string;
  /** Token restringido mfa_challenge: Bearer de /mfa/verify (contrato 1.17.0). */
  mfaChallengeToken?: string;
  memberships?: Membership[];
}

/** Respuesta de selección/cambio de contexto (ContextTokenResponse). */
interface ContextTokenResponse {
  accessToken: string;
  expiresAtUtc: string;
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

/** Extrae el company_id del token contextual. */
function companyIdFromToken(accessToken: string): string | null {
  const payload = decodeJwtPayload(accessToken);
  const companyId = payload['company_id'];
  return typeof companyId === 'string' ? companyId : null;
}

/** Extrae el membership_id del token contextual. */
function membershipIdFromToken(accessToken: string): string | null {
  const payload = decodeJwtPayload(accessToken);
  const membershipId = payload['membership_id'];
  return typeof membershipId === 'string' ? membershipId : null;
}

/** Lee un claim de texto del token en memoria (null si no hay sesión). */
function claimFromMemory(claim: string): string | null {
  const token = getAccessToken();
  const value = token !== null ? decodeJwtPayload(token)[claim] : undefined;
  return typeof value === 'string' ? value : null;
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
  const [memberships, setMemberships] = useState<Membership[]>(
    () => readSessionMetadata(claimFromMemory('sub'))?.memberships ?? []
  );
  const [activeCompanyId, setActiveCompanyId] = useState<string | null>(() => claimFromMemory('company_id'));
  const [activeMembershipId, setActiveMembershipId] = useState<string | null>(() =>
    claimFromMemory('membership_id')
  );
  const [sessionId, setSessionIdState] = useState<string | null>(() => claimFromMemory('session_id'));
  // Ref espejo: las acciones encadenadas (login → selectContext) se ejecutan
  // con closures de un render anterior; el ref evita leer un sessionId obsoleto.
  const sessionIdRef = useRef<string | null>(sessionId);
  const setSessionId = (value: string | null): void => {
    sessionIdRef.current = value;
    setSessionIdState(value);
  };
  const pendingMfaSessionId = useRef<string | null>(null);
  // Token restringido del desafío MFA: solo vive en memoria y solo se usa en
  // /mfa/verify; jamás se guarda como token de sesión (Doc 16 §3.1 regla 1).
  const pendingMfaChallengeToken = useRef<string | null>(null);

  // Metadatos sin tokens para reconstruir el contexto al recargar (Doc 16 §3.1).
  useEffect(() => {
    const currentUserId = claimFromMemory('sub');
    if (isAuthenticated && currentUserId !== null) {
      saveSessionMetadata({ userId: currentUserId, activeCompanyId, memberships });
    }
  }, [isAuthenticated, activeCompanyId, memberships]);

  const applyContextToken = (accessToken: string, expiresAtUtc: string): void => {
    setTokens({ accessToken, expiresAtUtc });
    setActiveRole(roleFromToken(accessToken));
    setIsAuthenticated(true);
    setActiveCompanyId(companyIdFromToken(accessToken));
    setActiveMembershipId(membershipIdFromToken(accessToken));
  };

  const login = async (identifier: string, password: string): Promise<LoginOutcome> => {
    const result = await client.post<LoginResponse>('/api/v1/auth/login', { identifier, password });
    const data = result.data;
    const available = data.memberships ?? [];
    setSessionId(data.sessionId);
    setMemberships(available);
    if (data.mfaRequired) {
      // Desafío MFA pendiente (Doc 04 §6.4): sin tokens hasta verificar.
      pendingMfaSessionId.current = data.sessionId;
      pendingMfaChallengeToken.current = data.mfaChallengeToken ?? null;
      if (typeof data.mfaEnrollmentToken === 'string') {
        return { kind: 'mfa-enrollment-required', enrollmentToken: data.mfaEnrollmentToken };
      }
      return { kind: 'mfa-required', challengeType: data.mfaChallengeType ?? null };
    }
    if (data.accessToken !== undefined && data.expiresAtUtc !== undefined) {
      applyContextToken(data.accessToken, data.expiresAtUtc);
    }
    return { kind: 'authenticated', memberships: available };
  };

  const verifyMfa = async (factorType: string, code: string): Promise<void> => {
    const challengeSessionId = pendingMfaSessionId.current ?? sessionIdRef.current;
    if (challengeSessionId === null) {
      throw new Error('No hay un desafío MFA pendiente.');
    }
    const payload = { sessionId: challengeSessionId, factorType, code };
    const challengeToken = pendingMfaChallengeToken.current;
    const result =
      challengeToken !== null
        ? await client.postWithToken<ContextTokenResponse>('/api/v1/auth/mfa/verify', challengeToken, payload)
        : await client.post<ContextTokenResponse>('/api/v1/auth/mfa/verify', payload);
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    pendingMfaSessionId.current = null;
    pendingMfaChallengeToken.current = null;
  };

  const stepUp = async (code: string): Promise<void> => {
    const result = await client.post<ContextTokenResponse>('/api/v1/auth/mfa/verify', {
      sessionId: sessionIdRef.current,
      factorType: 'Totp',
      code
    });
    // La verificación emite un token global: solo reemplaza al vigente si no
    // hace perder el contexto de empresa activo.
    if (companyIdFromToken(result.data.accessToken) === activeCompanyId) {
      applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    }
  };

  const enrollTotp = async (enrollmentToken: string, totpCode?: string): Promise<TotpEnrollment> => {
    const result = await client.postWithToken<TotpEnrollment>('/api/v1/auth/mfa/enroll', enrollmentToken, {
      userId: decodeJwtPayload(enrollmentToken)['sub'],
      factorType: 'Totp',
      ...(totpCode !== undefined ? { totpCode } : {})
    });
    return result.data;
  };

  const selectContext = async (companyId: string): Promise<void> => {
    const sessionId = sessionIdRef.current;
    if (sessionId === null) {
      throw new Error('No hay una sesión activa para seleccionar contexto.');
    }
    const result = await client.post<ContextTokenResponse>('/api/v1/auth/select-context', {
      sessionId,
      companyId
    });
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    setActiveCompanyId(companyId);
  };

  const switchContext = async (companyId: string): Promise<void> => {
    const sessionId = sessionIdRef.current;
    if (sessionId === null) {
      throw new Error('No hay una sesión activa para cambiar de contexto.');
    }
    const result = await client.post<ContextTokenResponse>('/api/v1/auth/switch-context', {
      sessionId,
      companyId
    });
    applyContextToken(result.data.accessToken, result.data.expiresAtUtc);
    setActiveCompanyId(companyId);
  };

  const logout = async (): Promise<void> => {
    const sessionId = sessionIdRef.current;
    try {
      if (sessionId !== null) {
        await client.post('/api/v1/auth/logout', { sessionId });
      }
    } finally {
      clearTokens();
      clearSessionMetadata();
      setIsAuthenticated(false);
      setActiveRole(null);
      setActiveCompanyId(null);
      setActiveMembershipId(null);
      setMemberships([]);
      setSessionId(null);
    }
  };

  const refresh = async (): Promise<boolean> => client.refreshSilently();

  // Un rol de empresa sin CompanyId es la sesión base previa a la selección de
  // contexto (Doc 16 §3.2): todavía no pertenece a ningún portal.
  const rolePortal = portalForRole(activeRole);
  const portal = rolePortal === 'company' && activeCompanyId === null ? null : rolePortal;

  const value: SessionContextValue = {
    userId: isAuthenticated ? claimFromMemory('sub') : null,
    isAuthenticated,
    sessionId,
    activeCompanyId,
    activeMembershipId,
    activeRole,
    memberships,
    portal,
    login,
    verifyMfa,
    stepUp,
    enrollTotp,
    selectContext,
    switchContext,
    logout,
    refresh
  };

  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}
