/** Sesión, MFA y contexto (Doc 16 §3 y §5.2): E2E-1 a E2E-6, E2E-8, E2E-9 y E2E-14. */
import {
  enterCompanyPortal,
  enterPlatformPortal,
  expect,
  openSection,
  submitLogin,
  test
} from './support/fixtures';
import { COMPANY_A, COMPANY_B, COMPANY_STRONG_MFA, PAID_INVOICE, TOTP_CODE, TOTP_SEED, USERS } from './support/seed';

test('E2E-1: login multi-empresa → selección de empresa → portal correcto', async ({ page }) => {
  await submitLogin(page, USERS.multiCompany);

  await expect(page.getByRole('heading', { name: 'Seleccione la empresa de trabajo' })).toBeVisible();
  await expect(page.getByRole('listitem')).toHaveCount(2);
  await page.getByRole('button', { name: new RegExp(COMPANY_B) }).click();

  await expect(page.getByRole('heading', { name: 'Resumen de su empresa' })).toBeVisible();
  await expect(page.locator('.cmp-context')).toContainText(COMPANY_B);
  await expect(page.locator('.cmp-context')).toContainText('Company Administrator');
});

test('E2E-2: CMP Admin no entra al Portal de Plataforma sin MFA', async ({ page, api }) => {
  await submitLogin(page, USERS.platformAdmin);
  await expect(page.getByRole('heading', { name: 'Verificación en dos pasos' })).toBeVisible();

  // Código incorrecto: error visible y sin acceso.
  await page.getByLabel(/TOTP/).fill('000000');
  await page.getByRole('button', { name: 'Verificar código' }).click();
  await expect(page.getByRole('alert')).toHaveText('Código MFA incorrecto.');

  // Saltarse el desafío con la URL directa tampoco da acceso.
  await page.goto('/plataforma');
  await expect(page).toHaveURL(/\/login/);
  expect(api.received('GET', '/api/v1/administration/dashboard')).toHaveLength(0);

  await enterPlatformPortal(page, USERS.platformAdmin);
});

test('E2E-3: MFA exigido sin factor → enrolamiento guiado antes del token', async ({ page, api }) => {
  await submitLogin(page, USERS.newPlatformAdmin);
  await expect(page.getByRole('heading', { name: 'Configurar verificación en dos pasos' })).toBeVisible();

  await page.getByRole('button', { name: 'Configurar aplicación autenticadora' }).click();
  await expect(page.getByText(TOTP_SEED)).toBeVisible();

  await page.getByLabel('Código de verificación').fill('000000');
  await page.getByRole('button', { name: 'Confirmar inscripción' }).click();
  await expect(page.getByRole('alert')).toHaveText('El código TOTP no es válido.');

  await page.getByLabel('Código de verificación').fill(TOTP_CODE);
  await page.getByRole('button', { name: 'Confirmar inscripción' }).click();
  await expect(page.getByRole('status')).toContainText('Factor inscrito');
  // La inscripción no abre sesión: ninguna cookie de refresh hasta verificar.
  expect(await page.context().cookies()).toEqual([]);
  expect(api.received('GET', '/api/v1/administration/dashboard')).toHaveLength(0);

  await enterPlatformPortal(page, USERS.newPlatformAdmin);
});

test('E2E-4: switch-context sin credenciales, con datos nuevos y caché limpia', async ({ page, api }) => {
  await submitLogin(page, USERS.multiCompany);
  await page.getByRole('button', { name: new RegExp(COMPANY_A) }).click();
  await openSection(page, 'Facturas');
  await expect(page.getByRole('cell', { name: 'FAC-A-001' })).toBeVisible();

  api.requests.length = 0;
  await page.getByLabel('Cambiar de empresa').selectOption(COMPANY_B);
  await expect(page.locator('.cmp-context')).toContainText(COMPANY_B);
  await openSection(page, 'Facturas');
  await expect(page.getByRole('cell', { name: 'FAC-B-001' })).toBeVisible();
  await expect(page.getByText(/FAC-A-/)).toHaveCount(0);

  // Ni credenciales de nuevo ni datos de la caché anterior.
  expect(api.received('POST', '/api/v1/auth/login')).toHaveLength(0);
  expect(api.received('GET', '/api/v1/billing-documents').length).toBeGreaterThan(0);

  // La recarga conserva la empresa activa y el selector.
  await page.reload();
  await expect(page.getByLabel('Cambiar de empresa')).toHaveValue(COMPANY_B);
  await expect(page.getByRole('cell', { name: 'FAC-B-001' })).toBeVisible();

  // Defensa CSRF (Doc 16 §3.1 regla 4).
  const [switchRequest] = api.received('POST', '/api/v1/auth/switch-context');
  expect(switchRequest?.headers['x-requested-with']).toBe('CMP-SPA');
});

test('E2E-5: anular factura pagada exige step-up; cancelar no tiene efecto', async ({ page, api }) => {
  await enterPlatformPortal(page, USERS.platformAdmin);
  await openSection(page, 'Facturas');
  const row = page.getByRole('row', { name: /FAC-A-002/ });
  const stepUp = page.getByRole('dialog', { name: 'Confirmación adicional requerida' });
  const requestVoid = async (): Promise<void> => {
    await row.getByRole('button', { name: 'Anular' }).click();
    await page.getByLabel('Motivo de la anulación').fill('Registro duplicado');
    await page.getByRole('button', { name: 'Continuar con la anulación' }).click();
    await expect(stepUp).toBeVisible();
  };
  const voidPath = `/api/v1/billing-documents/${PAID_INVOICE}/void`;

  await requestVoid();
  await stepUp.getByRole('button', { name: 'Cancelar' }).click();
  await expect(stepUp).toHaveCount(0);
  await expect(row).toContainText('Paid');
  expect(api.received('POST', voidPath)).toHaveLength(0);

  await requestVoid();
  await stepUp.getByLabel('Código de verificación').fill('000000');
  await stepUp.getByRole('button', { name: 'Confirmar operación' }).click();
  await expect(stepUp.getByRole('alert')).toHaveText('Código MFA incorrecto.');
  expect(api.received('POST', voidPath)).toHaveLength(0);

  await stepUp.getByLabel('Código de verificación').fill(TOTP_CODE);
  await stepUp.getByRole('button', { name: 'Confirmar operación' }).click();
  await expect(row).toContainText('Anulada');
  expect(api.received('POST', voidPath).map((request) => request.body)).toEqual([
    { reason: 'Registro duplicado', specialAdministrativeConfirmation: true }
  ]);
});

test('E2E-6: cambio a empresa con MFA superior → desafío antes del token', async ({ page, api }) => {
  await submitLogin(page, USERS.strongMfaCompany);
  await page.getByRole('button', { name: new RegExp(COMPANY_A) }).click();
  const context = page.locator('.cmp-context');
  await expect(context).toContainText(COMPANY_A);

  await page.getByLabel('Cambiar de empresa').selectOption(COMPANY_STRONG_MFA);
  const stepUp = page.getByRole('dialog', { name: 'Confirmación adicional requerida' });
  await expect(stepUp).toBeVisible();
  await expect(context).toContainText(COMPANY_A);

  await stepUp.getByLabel('Código de verificación').fill(TOTP_CODE);
  await stepUp.getByRole('button', { name: 'Confirmar operación' }).click();
  await expect(context).toContainText(COMPANY_STRONG_MFA);
  await expect(stepUp).toHaveCount(0);
  expect(api.received('POST', '/api/v1/auth/switch-context')).toHaveLength(2);
});

test('E2E-8: ningún token en Web Storage; el refresh solo en cookie HttpOnly', async ({ page, context }) => {
  await enterCompanyPortal(page, USERS.singleCompany);

  const readable = await page.evaluate(() =>
    JSON.stringify([{ ...window.localStorage }, { ...window.sessionStorage }, document.cookie])
  );
  // Un JWT empieza por "eyJ"; el refresh token es el valor de la cookie.
  const [cookie] = await context.cookies(`${new URL(page.url()).origin}/api/v1/auth/refresh`);
  expect(cookie).toMatchObject({
    name: 'cmp_refresh',
    httpOnly: true,
    secure: true,
    sameSite: 'Strict',
    path: '/api/v1/auth'
  });
  expect(readable).not.toContain('eyJ');
  expect(readable).not.toContain(cookie!.value);
});

test('E2E-9: access token expirado o perdido → renovación silenciosa con la cookie', async ({ page, api }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  api.requests.length = 0;

  // Expiración en el servidor: la petición se reintenta sin que el usuario lo note.
  api.expireAccessTokens();
  await openSection(page, 'Facturas');
  await expect(page.getByRole('cell', { name: 'FAC-A-001' })).toBeVisible();
  const [refresh, ...rest] = api.received('POST', '/api/v1/auth/refresh');
  expect(rest).toEqual([]);
  expect(refresh?.headers.cookie).toContain('cmp_refresh=');
  expect(refresh?.headers['x-requested-with']).toBe('CMP-SPA');

  // Recarga: el token en memoria se pierde y la cookie restaura sesión y empresa.
  await page.reload();
  // Con los datos ya cargados: una petición en vuelo al revocar redirigiría antes del clic.
  await expect(page.getByRole('cell', { name: 'FAC-A-001' })).toBeVisible();
  expect(api.received('POST', '/api/v1/auth/login')).toHaveLength(0);

  // Sesión revocada: la renovación falla y se vuelve al login.
  api.activeSessions(USERS.singleCompany).forEach((id) => api.revoke(id));
  await page.getByRole('navigation').getByRole('link', { name: 'Licencias' }).click();
  await expect(page).toHaveURL(/\/login/);
});

test('E2E-14: el usuario consulta sus sesiones, cierra una y cierra las demás', async ({ page, api }) => {
  const user = USERS.singleCompany;
  const oldest = api.openSession(user, '2026-03-07T14:30:00Z');
  api.openSession(user, '2026-03-08T14:30:00Z');
  api.openSession(user, '2026-03-09T14:30:00Z');
  const foreign = api.openSession(USERS.multiCompany, '2026-03-07T14:30:00Z');
  await enterCompanyPortal(page, user);
  await openSection(page, 'Mis sesiones');

  const rows = page.locator('tbody tr');
  await expect(rows).toHaveCount(4);
  await page.getByRole('row', { name: /07\/03\/2026 11:30/ }).getByRole('button').click();
  await expect(rows).toHaveCount(3);
  expect(api.activeSessions(user)).not.toContain(oldest);

  await page.getByRole('button', { name: 'Cerrar las demás sesiones' }).click();
  await expect(rows).toHaveCount(1);
  await expect(rows).toContainText('Sesión actual');
  expect(api.activeSessions(user)).toHaveLength(1);
  expect(api.activeSessions(USERS.multiCompany)).toEqual([foreign]);
});

test('logout: revoca la sesión, borra la cookie y protege las rutas privadas', async ({ page, context, api }) => {
  await enterCompanyPortal(page, USERS.singleCompany);
  await page.getByRole('button', { name: 'Cerrar sesión' }).click();
  await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
  expect(api.activeSessions(USERS.singleCompany)).toEqual([]);
  expect(await context.cookies()).toEqual([]);

  await page.goto('/empresa');
  await expect(page).toHaveURL(/\/login/);
});

test('credenciales inválidas: error visible, sin renovación ni recarga', async ({ page, api }) => {
  await submitLogin(page, { ...USERS.singleCompany, password: 'incorrecta' });
  await expect(page.getByRole('alert')).toHaveText('Credenciales inválidas o cuenta no disponible.');
  // Solo el intento de restauración al cargar la página.
  expect(api.received('POST', '/api/v1/auth/refresh')).toHaveLength(1);
  await expect(page.getByLabel('Contraseña')).toHaveValue('incorrecta');
});
