/**
 * Configuración Playwright (Doc 16 §5.2, Doc 17 §2.1): suite E2E-1..E2E-15.
 *
 * Se prueba el build de producción de la SPA servido por `vite preview`, cuyo
 * proxy envía `/api` a un doble HTTP del API (e2e/support/apiDouble.ts) que
 * valida cada petición y respuesta contra contracts/openapi/v1/cmp-api.v1.yaml.
 * El backend real se cubre en Cmp.IntegrationTests; la ejecución contra Staging
 * pertenece a W4-T8.
 */
import { defineConfig, devices } from '@playwright/test';
import { API_PORT, WEB_PORT } from './e2e/support/ports';

const webUrl = `http://localhost:${WEB_PORT}`;

export default defineConfig({
  testDir: './e2e',
  // Un único doble del API con estado reiniciado por prueba: ejecución en serie.
  workers: 1,
  forbidOnly: Boolean(process.env['CI']),
  // Sin reintentos: una prueba inestable debe verse, no ocultarse.
  retries: 0,
  reporter: process.env['CI'] ? [['list'], ['html', { open: 'never' }]] : 'list',
  timeout: 30_000,
  use: {
    baseURL: webUrl,
    locale: 'es-UY',
    // Distinta de la Zona Horaria Comercial: detecta formateos en hora local.
    timezoneId: 'Asia/Tokyo',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure'
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], locale: 'es-UY' } }],
  webServer: {
    command: `npm run build && npx vite preview --port ${WEB_PORT} --strictPort`,
    url: webUrl,
    env: { CMP_API_URL: `http://localhost:${API_PORT}` },
    reuseExistingServer: false,
    timeout: 120_000
  }
});
