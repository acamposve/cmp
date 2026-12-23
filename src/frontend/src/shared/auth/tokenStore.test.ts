import { afterEach, describe, expect, it } from 'vitest';
import {
  clearTokens,
  getAccessToken,
  getExpiresAtUtc,
  hasAccessToken,
  isExpiringSoon,
  setTokens
} from './tokenStore';

// Doc 16 §3.1 / U8: el token vive SOLO en memoria; jamás en Web Storage.

describe('tokenStore en memoria (Doc 16 §3.1)', () => {
  afterEach(() => {
    clearTokens();
  });

  it('guarda y recupera el token solo en memoria', () => {
    setTokens({ accessToken: 'jwt-de-prueba', expiresAtUtc: '2099-01-01T00:00:00Z' });
    expect(getAccessToken()).toBe('jwt-de-prueba');
    expect(getExpiresAtUtc()).toBe('2099-01-01T00:00:00Z');
    expect(hasAccessToken()).toBe(true);
  });

  it('jamás persiste tokens en localStorage o sessionStorage', () => {
    setTokens({ accessToken: 'jwt-secreto', expiresAtUtc: '2099-01-01T00:00:00Z' });
    // Este test VERIFICA la prohibición (Doc 16 §3.1 regla 1 / U8): accede a
    // Web Storage solo para comprobar que NO contiene tokens.
    // eslint-disable-next-line no-restricted-globals
    expect(localStorage.length).toBe(0);
    // eslint-disable-next-line no-restricted-globals
    expect(sessionStorage.length).toBe(0);
  });

  it('clearTokens elimina todo rastro de la sesión', () => {
    setTokens({ accessToken: 'jwt', expiresAtUtc: '2099-01-01T00:00:00Z' });
    clearTokens();
    expect(getAccessToken()).toBeNull();
    expect(hasAccessToken()).toBe(false);
  });

  it('isExpiringSoon detecta tokens a menos de 30 segundos de expirar', () => {
    const soon = new Date(Date.now() + 10_000).toISOString();
    setTokens({ accessToken: 'jwt', expiresAtUtc: soon });
    expect(isExpiringSoon()).toBe(true);

    const later = new Date(Date.now() + 10 * 60_000).toISOString();
    setTokens({ accessToken: 'jwt', expiresAtUtc: later });
    expect(isExpiringSoon()).toBe(false);
  });

  it('isExpiringSoon devuelve false sin sesión', () => {
    expect(isExpiringSoon()).toBe(false);
  });
});
