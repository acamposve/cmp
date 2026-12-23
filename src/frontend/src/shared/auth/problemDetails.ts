/**
 * Manejo de errores RFC 9457 (application/problem+json) — Doc 16 §3.4, Doc 09 §2.4.
 * La UI muestra título y detalle seguro en español con el correlationId visible
 * y copiable; jamás stack traces, SQL ni detalles de infraestructura (§17.1).
 */

/** Documento Problem Details RFC 9457 emitido por el backend. */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  /** Código estable de error del backend (p. ej. "csrf_origin_rejected"). */
  code?: string;
  /** Identificador de correlación (X-Correlation-Id) para soporte técnico. */
  correlationId?: string;
  /** Errores de validación por campo (ASP.NET Core ProblemDetails extendido). */
  errors?: Record<string, string[]>;
}

/** Error tipado que la UI recibe de cualquier llamada al API. */
export class ApiError extends Error {
  readonly status: number;
  readonly problem: ProblemDetails;
  /** Identificador de correlación de la petición fallida (para soporte). */
  readonly correlationId: string | null;

  constructor(status: number, problem: ProblemDetails, correlationId: string | null) {
    super(problem.title ?? 'Error inesperado');
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
    this.correlationId = correlationId;
  }
}

/** Mensajes en español por código de estado (sin exponer detalles internos). */
const STATUS_MESSAGES: Record<number, string> = {
  400: 'La solicitud contiene datos inválidos. Revise los campos e intente nuevamente.',
  401: 'Su sesión expiró o no es válida. Inicie sesión nuevamente.',
  403: 'No tiene permisos para realizar esta operación.',
  404: 'El recurso solicitado no existe.',
  409: 'La operación entra en conflicto con el estado actual del recurso.',
  429: 'Demasiadas solicitudes. Reintente en unos segundos.',
  500: 'Ocurrió un error interno. Si el problema persiste, contacte a soporte.',
  503: 'El servicio no está disponible temporalmente. Reintente más tarde.'
};

/**
 * Traduce un error del API a un mensaje amigable en español.
 * Prioriza el `detail` seguro del backend; si no existe, usa el mensaje
 * por código de estado; jamás expone detalles internos.
 */
export function describeApiError(error: unknown): string {
  if (error instanceof ApiError) {
    const detail = error.problem.detail?.trim();
    if (detail !== undefined && detail.length > 0) {
      return detail;
    }
    const byStatus = error.status !== undefined ? STATUS_MESSAGES[error.status] : undefined;
    return byStatus ?? 'Ocurrió un error inesperado. Contacte a soporte si persiste.';
  }
  if (error instanceof Error) {
    return 'No se pudo comunicar con el servidor. Verifique su conexión e intente nuevamente.';
  }
  return 'Ocurrió un error inesperado.';
}

/**
 * Indica si el error lleva el código estable dado. El backend lo publica en
 * `code` (contrato RFC 9457) y, en los endpoints de Identity, en `title`.
 */
export function hasProblemCode(error: unknown, code: string): boolean {
  return error instanceof ApiError && (error.problem.code === code || error.problem.title === code);
}

/** Extrae el correlationId de un error (para mostrarlo/copiarlo en la UI). */
export function correlationIdOf(error: unknown): string | null {
  if (error instanceof ApiError) {
    return error.correlationId ?? error.problem.correlationId ?? null;
  }
  return null;
}

/** Indica si el error es de demasiadas solicitudes (429) y extrae Retry-After. */
export function retryAfterSeconds(error: unknown): number | null {
  if (error instanceof ApiError && error.status === 429) {
    const retryAfter = error.problem.detail?.match(/Retry-After:\s*(\d+)/i);
    const seconds = retryAfter?.[1];
    return seconds !== undefined ? Number(seconds) : null;
  }
  return null;
}
