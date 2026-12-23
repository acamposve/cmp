/**
 * Generación de X-Correlation-Id (UUID v7) — Doc 16 §3.4, Doc 09 §6.3.
 * Cada petición del frontend genera o propaga un identificador de correlación
 * que el backend propaga a auditoría, Outbox y webhooks (Doc 15 §4.1).
 */

/**
 * Genera un UUID v7 (ordenado por tiempo) sin dependencias externas.
 * Sigue RFC 9562: 48 bits de timestamp Unix-ms + versión 7 + aleatorio CSPRNG.
 */
export function generateCorrelationId(nowUtc: number = Date.now()): string {
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);

  // Timestamp Unix-ms en los primeros 6 bytes (big-endian).
  let timestamp = BigInt(nowUtc);
  for (let offset = 5; offset >= 0; offset--) {
    bytes[offset] = Number(timestamp & 0xffn);
    timestamp >>= 8n;
  }

  // Versión 7 y variante RFC.
  bytes[6] = ((bytes[6] ?? 0) & 0x0f) | 0x70;
  bytes[8] = ((bytes[8] ?? 0) & 0x3f) | 0x80;

  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
