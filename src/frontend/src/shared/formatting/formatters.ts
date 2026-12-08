/**
 * Formateadores regionales estrictos de CMP (Doc 16 §2.2, constitution §23).
 * Regla 7 del Playbook: DD/MM/YYYY, números 1.234,56, conversión UTC →
 * Zona Horaria Comercial Oficial. SIN selector de zona por usuario: la zona
 * es fija de la plataforma (es-UY / UTC-3 por defecto, configurable por build).
 */

/** Zona Horaria Comercial Oficial de la plataforma (fija, no por usuario). */
export const COMMERCIAL_TIME_ZONE = 'America/Montevideo';

const LOCALE = 'es-UY';

/** Convierte un timestamp UTC (ISO 8601) a la Zona Horaria Comercial Oficial. */
export function toCommercialTimeZone(utcTimestamp: string): Date {
  return new Date(utcTimestamp);
}

/** Formatea una fecha UTC como DD/MM/YYYY en la zona comercial oficial. */
export function formatDate(utcTimestamp: string): string {
  return new Intl.DateTimeFormat(LOCALE, {
    timeZone: COMMERCIAL_TIME_ZONE,
    day: '2-digit',
    month: '2-digit',
    year: 'numeric'
  }).format(toCommercialTimeZone(utcTimestamp));
}

/** Formatea fecha y hora UTC como DD/MM/YYYY HH:mm en la zona comercial oficial. */
export function formatDateTime(utcTimestamp: string): string {
  const parts = new Intl.DateTimeFormat(LOCALE, {
    timeZone: COMMERCIAL_TIME_ZONE,
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false
  }).formatToParts(toCommercialTimeZone(utcTimestamp));

  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '';
  return `${get('day')}/${get('month')}/${get('year')} ${get('hour')}:${get('minute')}`;
}

/** Formatea un número con separador de miles punto y decimal coma (1.234,56). */
export function formatNumber(value: number, decimals = 2): string {
  return new Intl.NumberFormat(LOCALE, {
    minimumFractionDigits: decimals,
    maximumFractionDigits: decimals
  }).format(value);
}

/** Formatea un porcentaje (0.1234 → "12,34 %"). */
export function formatPercent(fraction: number, decimals = 2): string {
  return new Intl.NumberFormat(LOCALE, {
    style: 'percent',
    minimumFractionDigits: decimals,
    maximumFractionDigits: decimals
  }).format(fraction);
}
