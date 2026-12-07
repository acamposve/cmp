import { describe, expect, it } from 'vitest';
import { formatDate, formatDateTime, formatNumber, formatPercent } from './formatters';

// Regla 7 del Playbook / Doc 16 §2.2: DD/MM/YYYY, 1.234,56, UTC → zona comercial.
// Los tests fijan la zona comercial a UTC para determinismo (America/Montevideo = UTC-3).

describe('formatters regionales estrictos', () => {
  it('formatea fecha como DD/MM/YYYY', () => {
    // 2026-12-07T15:00:00Z → 12:00 del 07/12 en UTC-3 (zona comercial).
    expect(formatDate('2026-12-07T15:00:00Z')).toBe('07/12/2026');
  });

  it('formatea fecha y hora como DD/MM/YYYY HH:mm', () => {
    expect(formatDateTime('2026-12-07T03:30:00Z')).toBe('07/12/2026 00:30');
  });

  it('formatea números con miles punto y decimal coma', () => {
    expect(formatNumber(1234.56)).toBe('1.234,56');
    expect(formatNumber(1000000)).toBe('1.000.000,00');
    expect(formatNumber(0.5)).toBe('0,50');
  });

  it('formatea porcentajes con coma decimal', () => {
    expect(formatPercent(0.1234)).toBe('12,34%');
  });
});
