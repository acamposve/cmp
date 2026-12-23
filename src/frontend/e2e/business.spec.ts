/** Vistas de negocio y permisos (Doc 16 §4, §5): E2E-7, E2E-10 a E2E-13 y E2E-15. */
import { readFile } from 'node:fs/promises';
import type { Page } from '@playwright/test';
import { enterCompanyPortal, enterPlatformPortal, expect, openSection, test } from './support/fixtures';
import { INVOICE_DOCUMENT, INVOICE_PDF, USERS } from './support/seed';

/** Importes, símbolos o códigos de moneda e impuestos (constitution §2.2). */
const MONETARY = /[$€£]|\b(USD|EUR|UYU|ARS|BRL|IVA|importe|monto|saldo|total a pagar)\b/i;

async function expectNoMonetaryData(page: Page): Promise<void> {
  // Excluye la nota que explica precisamente que no se muestran importes.
  const text = (await page.locator('.cmp-content').innerText()).replace(/^.*los importes no se exponen.*$/m, '');
  expect(text).not.toMatch(MONETARY);
}

test('E2E-7: visor PDF de factura con páginas, zoom y descarga', async ({ page, api }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  await openSection(page, 'Facturas');
  await page.getByRole('button', { name: 'Documento' }).click();

  const frame = page.getByTitle('factura-FAC-A-001.pdf');
  await expect(frame).toHaveAttribute('sandbox', '');
  await expect(frame).toHaveAttribute('src', /^blob:/);
  /**
   * Tamaño real de la página renderizada dentro del iframe. El iframe navega al
   * cambiar de página y leerlo en ese instante lanza un error: toPass reintenta.
   */
  const image = page.frameLocator('iframe[title="factura-FAC-A-001.pdf"]').locator('img');
  const expectSize = (width: number, height: number): Promise<void> =>
    expect(async () => {
      expect(await image.evaluate((node: HTMLImageElement) => [node.naturalWidth, node.naturalHeight])).toEqual([
        width,
        height
      ]);
    }).toPass({ timeout: 5_000 });

  await expect(page.getByText('Página 1 de 2')).toBeVisible();
  await expectSize(200, 400);
  await page.getByRole('button', { name: 'Página siguiente' }).click();
  await expect(page.getByText('Página 2 de 2')).toBeVisible();
  await expectSize(400, 200);
  await expect(page.getByRole('button', { name: 'Página siguiente' })).toBeDisabled();
  await page.getByLabel('Ir a la página').fill('1');
  await expectSize(200, 400);

  await page.getByRole('button', { name: 'Acercar' }).click();
  await expect(page.getByLabel('Nivel de zoom')).toHaveText('125 %');
  await expectSize(250, 500);
  await page.getByRole('button', { name: 'Ajustar a página' }).click();
  await expectSize(300, 600);

  const downloading = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Descargar' }).click();
  const download = await downloading;
  expect(download.suggestedFilename()).toBe('factura-FAC-A-001.pdf');
  expect(await readFile(await download.path())).toEqual(INVOICE_PDF);

  // Ambas operaciones pasan por el proxy autenticado, que es el que audita.
  for (const operation of ['content', 'download']) {
    const [request] = api.received('GET', `/api/v1/documents/${INVOICE_DOCUMENT}/${operation}`);
    expect(request?.headers.authorization).toMatch(/^Bearer /);
  }

  await page.getByRole('button', { name: 'Cerrar', exact: true }).click();
  await expect(frame).toHaveCount(0);
});

test('E2E-10: error RFC 9457 en español con correlationId copiable', async ({ page, context, api }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  const correlationId = '01980000-0000-7000-8000-00000000e500';
  await enterCompanyPortal(page, USERS.singleCompany);
  api.failWith('/api/v1/licenses', correlationId);
  await openSection(page, 'Licencias');

  // La consulta reintenta con backoff antes de mostrar el error.
  const alert = page.getByRole('alert');
  await expect(alert).toBeVisible({ timeout: 15_000 });
  await expect(alert).toContainText('Ocurrió un error interno. Si el problema persiste, contacte a soporte.');
  await expect(alert).toContainText(correlationId);
  await expect(alert).not.toContainText('internal_error');

  await alert.getByRole('button', { name: 'Copiar identificador de correlación' }).click();
  await expect(alert.getByRole('button', { name: 'Copiado' })).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(correlationId);
});

test('E2E-11: Company Administrator no ve ni alcanza el Portal de Plataforma', async ({ page, api }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  await expect(page.getByRole('navigation').getByRole('link', { name: 'Auditoría' })).toHaveCount(0);

  for (const path of ['/plataforma', '/plataforma/empresas', '/plataforma/auditoria']) {
    await page.goto(path);
    await expect(page.getByRole('alert')).toContainText('No tiene permisos para acceder a esta sección.');
    await expect(page.getByRole('navigation', { name: 'Portal de Empresa' })).toBeVisible();
  }
  for (const path of ['/administration/dashboard', '/companies', '/audit/entries']) {
    expect(api.received('GET', `/api/v1${path}`)).toHaveLength(0);
  }
});

test('E2E-11: CMP Admin Operational ve facturas pero no puede anularlas', async ({ page }) => {
  await enterPlatformPortal(page, USERS.platformOperator);
  await openSection(page, 'Facturas');
  await expect(page.getByRole('cell', { name: 'FAC-A-002' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Anular' })).toHaveCount(0);
});

test('E2E-12: fechas DD/MM/YYYY en zona comercial y miles con punto', async ({ page }) => {
  await enterPlatformPortal(page, USERS.platformAdmin);
  const dashboard = page.locator('.cmp-kpi-grid');
  await expect(dashboard).toContainText('1.234');
  await expect(dashboard).toContainText('1.234.567');

  await openSection(page, 'Facturas');
  await expect(page.getByRole('row', { name: /FAC-A-001/ })).toContainText('07/03/2026');
  // 01:00 UTC del 8 de marzo → 7 de marzo en la zona comercial.
  await expect(page.getByRole('row', { name: /FAC-B-001/ })).toContainText('07/03/2026');

  await openSection(page, 'Auditoría');
  await expect(page.getByRole('row', { name: /UserLoggedIn/ })).toContainText('07/03/2026');
});

test('E2E-13: dashboard y facturas sin importes, monedas ni impuestos', async ({ page, api }) => {
  await enterPlatformPortal(page, USERS.platformAdmin);
  // Contadores en español y enteros: ningún decimal que parezca un importe.
  const counters = page.locator('.cmp-kpi-grid li');
  await expect(counters).toHaveCount(Object.keys(api.data.dashboard).length);
  await expect(counters.filter({ hasText: 'Empresas activas' })).toContainText('1.234');
  for (const value of await page.locator('.cmp-kpi-value').allInnerTexts()) {
    expect(value).toMatch(/^\d{1,3}(\.\d{3})*$/);
  }
  await expectNoMonetaryData(page);

  await openSection(page, 'Facturas');
  await expect(page.getByRole('cell', { name: 'FAC-A-001' })).toBeVisible();
  await expectNoMonetaryData(page);
});

test('E2E-15: autoservicio de privacidad — consentimientos y solicitud de acceso', async ({ page, api }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  await openSection(page, 'Mi privacidad');
  await expect(page.getByRole('row', { name: /Comunicaciones operativas/ })).toContainText('01/02/2026');

  await page.getByRole('button', { name: 'Solicitar acceso a mis datos' }).click();
  await expect(page.getByText('Su solicitud de acceso fue presentada.')).toBeVisible();
  await expect(page.getByRole('row', { name: /Access/ })).toContainText('Submitted');
  expect(api.received('POST', '/api/v1/privacy/requests').map((request) => request.body)).toEqual([
    { requestType: 'Access' }
  ]);
});

test('vistas de plataforma: empresas, incidentes y privacidad según contrato', async ({ page, api }) => {
  api.data.privacyRequests.push({
    requestId: '01980000-0000-7000-8000-000000000601',
    userId: USERS.singleCompany.id,
    requestType: 'Erasure',
    status: 'Submitted',
    submittedAt: '2026-03-07T14:30:00Z',
    dueAt: '2026-04-06T14:30:00Z'
  });
  await enterPlatformPortal(page, USERS.platformAdmin);
  await openSection(page, 'Empresas');
  await expect(page.getByRole('row', { name: /Empresa Alfa/ })).toContainText('15/01/2026');
  await openSection(page, 'Incidentes de seguridad');
  await expect(page.getByRole('row', { name: /Patrón de acceso anómalo/ })).toContainText('07/03/2026');
  await openSection(page, 'Privacidad');
  await expect(page.getByRole('row', { name: /Erasure/ })).toContainText('07/03/2026');
});

test('vistas de empresa: perfil y licencias solo del contexto activo', async ({ page }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  await openSection(page, 'Perfil de la empresa');
  await expect(page.getByRole('row', { name: /Empresa Alfa/ })).toContainText('Active');
  await expect(page.getByText('Empresa Beta')).toHaveCount(0);
  await openSection(page, 'Licencias');
  await expect(page.locator('tbody tr')).toContainText(['15/01/2026']);
});
