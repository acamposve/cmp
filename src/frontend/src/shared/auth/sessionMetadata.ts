/**
 * Metadatos no sensibles de la sesión (Doc 16 §3.1: "Memoria + sessionStorage,
 * sin tokens"). El token renovado con la cookie es global, así que tras recargar
 * la página hacen falta la empresa activa y las membresías para reconstruir el
 * contexto. Aquí jamás se guarda un token: solo identificadores y roles, y el
 * backend vuelve a validar la membresía al emitir el token contextual.
 */
/* eslint-disable no-restricted-globals -- única excepción: metadatos sin tokens */

export interface SessionMetadata {
  /** Titular de los metadatos: se ignoran si la sesión renovada es de otro usuario. */
  userId: string;
  activeCompanyId: string | null;
  memberships: Array<{ companyId: string; membershipId: string; role: string }>;
}

const STORAGE_KEY = 'cmp.session-metadata';

export function saveSessionMetadata(metadata: SessionMetadata): void {
  sessionStorage.setItem(STORAGE_KEY, JSON.stringify(metadata));
}

/** Metadatos guardados del usuario indicado, o null si no hay o son de otro. */
export function readSessionMetadata(userId: unknown): SessionMetadata | null {
  try {
    const metadata = JSON.parse(sessionStorage.getItem(STORAGE_KEY) ?? 'null') as SessionMetadata | null;
    return metadata?.userId === userId && Array.isArray(metadata?.memberships) ? metadata : null;
  } catch {
    return null;
  }
}

export function clearSessionMetadata(): void {
  sessionStorage.removeItem(STORAGE_KEY);
}
