/**
 * Permisos efectivos en la UI (Doc 16 §5.1, Doc 05 §5.3).
 * La UI consume permisos efectivos (no roles crudos) para OCULTAR o
 * DESHABILITAR acciones; la seguridad real reside en el backend y RLS.
 */
import { useQuery } from '@tanstack/react-query';
import { useSession } from '../auth/sessionContext';
import type { AuthClient } from '../auth/authClient';

/** Verificador de permisos efectivos del contexto activo. */
export interface PermissionChecker {
  /** true si el contexto activo tiene el permiso efectivo indicado. */
  can: (permission: string) => boolean;
  /** true mientras se cargan los permisos efectivos. */
  isLoading: boolean;
}

/** Respuesta del endpoint de permisos efectivos (Doc 05 §5.3). */
interface EffectivePermissionsResponse {
  permissions: string[];
}

/** Clave de caché de los permisos efectivos por membresía. */
export const EFFECTIVE_PERMISSIONS_KEY = 'effective-permissions';

/**
 * Hook de permisos efectivos (Doc 16 §5.1): consulta
 * GET /api/v1/memberships/{id}/effective-permissions y expone un verificador
 * `can(permission)`. La consulta usa la membresía activa del contexto; la
 * caché de TanStack Query se invalida al cambiar de contexto (Doc 16 §3.3).
 */
export function usePermissions(client: AuthClient): PermissionChecker {
  const { activeCompanyId, activeMembershipId } = useSession();

  const { data, isLoading } = useQuery({
    queryKey: [EFFECTIVE_PERMISSIONS_KEY, activeCompanyId],
    enabled: activeCompanyId !== null && activeMembershipId !== null,
    staleTime: 5 * 60 * 1000,
    queryFn: async () => {
      if (activeMembershipId === null) {
        return { permissions: [] as string[] };
      }
      const result = await client.get<EffectivePermissionsResponse>(
        `/api/v1/memberships/${activeMembershipId}/effective-permissions`
      );
      return result.data;
    }
  });

  const permissions = new Set(data?.permissions ?? []);

  return {
    can: (permission: string) => permissions.has(permission),
    isLoading
  };
}
