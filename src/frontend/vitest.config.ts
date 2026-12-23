import { defineConfig } from 'vitest/config';

// Configuración de pruebas unitarias del frontend (vitest + jsdom).
export default defineConfig({
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.{ts,tsx}'],
    globals: false
  }
});
