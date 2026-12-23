/**
 * Permisos efectivos en la UI (Doc 16 §5.1, Doc 05).
 * La UI consume permisos efectivos (no roles crudos) para OCULTAR o
 * DESHABILITAR acciones; la seguridad real reside en el backend y RLS.
 */
import { useSession } from '../auth/sessionContext';

/** Verificador de permisos efectivos del contexto activo. */
export interface PermissionChecker {
  /** true si el contexto activo tiene el permiso efectivo indicado. */
  can: (permission: string) => boolean;
}

/**
 * Hook de permisos efectivos. Los permisos se cargan al emitir el token y al
 * cambiar de contexto (GET /api/v1/memberships/{id}/effective-permissions, Doc 05).
 * En W4-T5 la fuente es el claim de roles del token; W4-T6 conectará la carga
 * explícita de permisos efectivos.
 */
export function usePermissions(): PermissionChecker {
  const { activeRole } = useSession();
  return {
    can: (permission: string) => {
      // Mientras no exista la carga explícita de permisos efectivos (W4-T6),
      // el rol de plataforma tiene todos los permisos administrativos.
      if (activeRole === 'CMP Admin Full') {
        return true;
      }
      // W4-T6: evaluar contra los permisos efectivos cargados del backend
      // (GET /api/v1/memberships/{id}/effective-permissions, Doc 05).
      void permission;
      return false;
    }
  };
}
