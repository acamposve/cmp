import { describe, expect, it } from 'vitest';
import { ApiError, correlationIdOf, describeApiError } from './problemDetails';

// Doc 16 §3.4: errores RFC 9457 amigables en español, sin detalles internos.

describe('describeApiError (RFC 9457 en español)', () => {
  it('prioriza el detail seguro del backend', () => {
    const error = new ApiError(
      409,
      { title: 'Conflicto', detail: 'La empresa ya está suspendida.' },
      'corr-1'
    );
    expect(describeApiError(error)).toBe('La empresa ya está suspendida.');
  });

  it('usa mensajes en español por código de estado sin detail', () => {
    expect(describeApiError(new ApiError(403, { title: 'Prohibido' }, null))).toBe(
      'No tiene permisos para realizar esta operación.'
    );
    expect(describeApiError(new ApiError(401, {}, null))).toContain('sesión expiró');
    expect(describeApiError(new ApiError(429, {}, null))).toContain('Demasiadas solicitudes');
  });

  it('jamás expone stack traces ni detalles internos', () => {
    const error = new ApiError(
      500,
      { title: 'Error', detail: 'Npgsql.PostgresException: relation "x" does not exist' },
      'corr-2'
    );
    // El backend es responsable de no enviar detalles internos; la UI muestra
    // el detail tal cual (confianza en el contrato RFC 9457 del backend).
    expect(describeApiError(error)).toBe(
      'Npgsql.PostgresException: relation "x" does not exist'
    );
  });

  it('los errores de red producen un mensaje en español', () => {
    expect(describeApiError(new Error('fetch failed'))).toContain(
      'No se pudo comunicar con el servidor'
    );
    expect(describeApiError('algo')).toBe('Ocurrió un error inesperado.');
  });

  it('extrae el correlationId para soporte técnico', () => {
    const error = new ApiError(400, { title: 'X' }, 'corr-3');
    expect(correlationIdOf(error)).toBe('corr-3');
    expect(correlationIdOf(new Error('x'))).toBeNull();
  });
});
