/** Fixtures de la suite: doble del API nuevo por prueba y pasos de sesión. */
import { expect, test as base, type Page } from '@playwright/test';
import { ApiDouble } from './apiDouble';
import { Contract } from './contract';
import { API_PORT } from './ports';
import { TOTP_CODE, type SeedUser } from './seed';

export { expect };

export const test = base.extend<{ api: ApiDouble }, { contract: Contract }>({
  contract: [
    // eslint-disable-next-line no-empty-pattern -- Playwright exige el patrón de desestructuración.
    async ({}, use) => {
      await use(new Contract());
    },
    { scope: 'worker' }
  ],
  // `auto`: siembra y limpieza en todas las pruebas, y contrato siempre verificado.
  api: [
    async ({ contract }, use) => {
      const api = new ApiDouble(contract);
      await api.start(API_PORT);
      await use(api);
      await api.stop();
      expect(api.violations, 'violaciones del contrato OpenAPI').toEqual([]);
    },
    { auto: true }
  ]
});

/** Envía el formulario de login. */
export async function submitLogin(page: Page, user: SeedUser): Promise<void> {
  await page.goto('/login');
  await page.getByLabel('Usuario o correo electrónico').fill(user.identifier);
  await page.getByLabel('Contraseña').fill(user.password);
  await page.getByRole('button', { name: 'Ingresar' }).click();
}

/** Supera un desafío MFA del login. */
export async function passMfaChallenge(page: Page): Promise<void> {
  await expect(page.getByRole('heading', { name: 'Verificación en dos pasos' })).toBeVisible();
  await page.getByLabel(/TOTP/).fill(TOTP_CODE);
  await page.getByRole('button', { name: 'Verificar código' }).click();
}

/** Login de un usuario de una sola empresa hasta su portal. */
export async function enterCompanyPortal(page: Page, user: SeedUser): Promise<void> {
  await submitLogin(page, user);
  await expect(page.getByRole('heading', { name: 'Resumen de su empresa' })).toBeVisible();
}

/** Login de un usuario de plataforma (MFA incluido) hasta su portal. */
export async function enterPlatformPortal(page: Page, user: SeedUser): Promise<void> {
  await submitLogin(page, user);
  await passMfaChallenge(page);
  await expect(page.getByRole('heading', { name: 'Dashboard operativo' })).toBeVisible();
}

/** Navega con el menú del portal (sin recargar la página). */
export async function openSection(page: Page, name: string): Promise<void> {
  await page.getByRole('navigation').getByRole('link', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
}
