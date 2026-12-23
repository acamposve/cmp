import { describe, expect, it } from 'vitest';
import { generateCorrelationId } from './correlationId';

// Doc 16 §3.4: X-Correlation-Id (UUID v7) en cada petición.

describe('generateCorrelationId (UUID v7)', () => {
  it('genera un UUID v7 con versión y variante correctas', () => {
    const id = generateCorrelationId();
    expect(id).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/
    );
  });

  it('codifica el timestamp dado en los primeros bits (orden temporal)', () => {
    const fixed = Date.UTC(2026, 11, 7, 15, 0, 0);
    const a = generateCorrelationId(fixed);
    const b = generateCorrelationId(fixed + 1000);
    // UUID v7 es ordenable lexicográficamente por timestamp.
    expect(a < b).toBe(true);
  });

  it('genera identificadores únicos', () => {
    const ids = new Set(Array.from({ length: 100 }, () => generateCorrelationId()));
    expect(ids.size).toBe(100);
  });
});
