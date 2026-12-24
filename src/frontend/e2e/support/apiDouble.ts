/**
 * Doble HTTP del CMP API para la suite E2E. Es un servidor real detrás del
 * proxy de Vite, así que cookies HttpOnly, cabeceras CSRF y tipos de contenido
 * recorren la red del navegador. Reproduce el comportamiento que describen los
 * Docs 04 y 16; `violations` acumula todo lo que se aparte del contrato.
 */
import { randomUUID } from 'node:crypto';
import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import { Contract } from './contract';
import {
  COMPANY_STRONG_MFA,
  createSeed,
  INVOICE_PDF,
  TOTP_CODE,
  TOTP_SEED,
  USERS,
  type Seed,
  type SeedUser
} from './seed';

interface Session {
  id: string;
  user: SeedUser;
  startedAtUtc: string;
  isActive: boolean;
  mfaSatisfied: boolean;
}

interface AccessToken {
  session: Session;
  companyId: string | null;
  role: string;
  expired: boolean;
}

export interface RecordedRequest {
  method: string;
  path: string;
  headers: IncomingMessage['headers'];
  body: unknown;
}

interface Reply {
  status: number;
  body?: unknown;
  pdf?: Buffer;
  cookie?: string;
}

const CSRF_PATHS = ['refresh', 'select-context', 'switch-context', 'logout'].map((name) => `/api/v1/auth/${name}`);
const ALL_USERS: SeedUser[] = Object.values(USERS);

export class ApiDouble {
  readonly violations: string[] = [];
  readonly requests: RecordedRequest[] = [];
  readonly data: Seed = createSeed();

  private readonly sessions: Session[] = [];
  private readonly accessTokens = new Map<string, AccessToken>();
  private readonly refreshTokens = new Map<string, Session>();
  private readonly enrollmentTokens = new Map<string, SeedUser>();
  /** Tokens restringidos mfa_challenge → sesión del desafío (W4-T7b). */
  private readonly challengeTokens = new Map<string, Session>();
  private readonly enrolled = new Set<string>();
  private readonly failures = new Map<string, string>();
  private readonly server: Server;

  constructor(private readonly contract: Contract) {
    this.server = createServer((request, response) => {
      this.serve(request, response).catch((error: unknown) => {
        this.violations.push(`Fallo del doble del API: ${String(error)}`);
        response.writeHead(500).end();
      });
    });
  }

  async start(port: number): Promise<void> {
    await new Promise<void>((resolve, reject) => {
      this.server.once('error', reject);
      this.server.listen(port, resolve);
    });
  }

  async stop(): Promise<void> {
    this.server.closeAllConnections();
    await new Promise((resolve) => this.server.close(resolve));
  }

  // ---- Controles de escenario ----

  /** Caduca los access tokens emitidos; la cookie de refresh sigue vigente. */
  expireAccessTokens(): void {
    this.accessTokens.forEach((token) => (token.expired = true));
  }

  /** Abre una sesión adicional del usuario, como si entrara desde otro equipo. */
  openSession(user: SeedUser, startedAtUtc: string): string {
    return this.createSession(user, startedAtUtc).id;
  }

  activeSessions(user: SeedUser): string[] {
    return this.sessions.filter((s) => s.user.id === user.id && s.isActive).map((s) => s.id);
  }

  /** Revoca una sesión en el servidor (p. ej. desde otro equipo). */
  revoke(sessionId: string): void {
    this.sessions.filter((s) => s.id === sessionId).forEach((s) => (s.isActive = false));
  }

  /** La ruta responde 500 con el correlationId indicado. */
  failWith(path: string, correlationId: string): void {
    this.failures.set(path, correlationId);
  }

  received(method: string, path: string): RecordedRequest[] {
    return this.requests.filter((request) => request.method === method && request.path === path);
  }

  // ---- Servidor ----

  private async serve(request: IncomingMessage, response: ServerResponse): Promise<void> {
    const url = new URL(request.url ?? '/', 'http://localhost');
    const method = request.method ?? 'GET';
    const chunks: Buffer[] = [];
    for await (const chunk of request) {
      chunks.push(chunk as Buffer);
    }
    const raw = Buffer.concat(chunks).toString('utf8');
    const body: unknown = raw.length > 0 ? JSON.parse(raw) : undefined;
    this.requests.push({ method, path: url.pathname, headers: request.headers, body });
    this.violations.push(
      ...this.contract.checkRequest(method, url.pathname, request.headers['content-type'], body)
    );

    const correlationId = String(request.headers['x-correlation-id'] ?? uuidV7());
    const reply = this.handle(method, url, request, body as Record<string, unknown> | undefined, correlationId);
    this.violations.push(...this.contract.checkResponse(method, url.pathname, reply.status, reply.body));

    const problem = reply.status >= 400 ? (reply.body as { correlationId: string }) : undefined;
    response.setHeader('X-Correlation-Id', problem?.correlationId ?? correlationId);
    if (reply.cookie !== undefined) {
      response.setHeader('Set-Cookie', reply.cookie);
    }
    if (reply.pdf !== undefined) {
      response.writeHead(reply.status, { 'Content-Type': 'application/pdf', 'Cache-Control': 'private, no-store' });
      response.end(reply.pdf);
    } else if (reply.body !== undefined) {
      response.writeHead(reply.status, {
        'Content-Type': problem !== undefined ? 'application/problem+json' : 'application/json'
      });
      response.end(JSON.stringify(reply.body));
    } else {
      response.writeHead(reply.status).end();
    }
  }

  private handle(
    method: string,
    url: URL,
    request: IncomingMessage,
    body: Record<string, unknown> | undefined,
    correlationId: string
  ): Reply {
    const path = url.pathname;
    const problem = (status: number, code: string, detail?: string): Reply => ({
      status,
      body: { type: 'about:blank', title: code, status, code, correlationId, ...(detail ? { detail } : {}) }
    });

    const failure = this.failures.get(path);
    if (failure !== undefined) {
      return {
        status: 500,
        body: { type: 'about:blank', title: 'internal_error', status: 500, code: 'http_500', correlationId: failure }
      };
    }
    if (CSRF_PATHS.includes(path) && request.headers['x-requested-with'] !== 'CMP-SPA') {
      return problem(403, 'csrf_origin_rejected');
    }

    const bearer = request.headers.authorization?.replace(/^Bearer /, '') ?? '';
    switch (`${method} ${path}`) {
      case 'POST /api/v1/auth/login':
        return this.login(body, problem);
      case 'POST /api/v1/auth/mfa/enroll':
        return this.enroll(bearer, body, problem);
      case 'POST /api/v1/auth/mfa/verify':
        return this.verifyMfa(bearer, body, problem);
      case 'POST /api/v1/auth/refresh':
        return this.refresh(request, problem);
    }

    const token = this.accessTokens.get(bearer);
    if (token === undefined || token.expired || !token.session.isActive) {
      return problem(401, 'token_invalid');
    }
    return this.authenticated(method, url, body, token, problem);
  }

  private createSession(user: SeedUser, startedAtUtc: string): Session {
    const session = { id: uuidV7(), user, startedAtUtc, isActive: true, mfaSatisfied: false };
    this.sessions.push(session);
    return session;
  }

  private login(body: Record<string, unknown> | undefined, problem: ProblemFactory): Reply {
    const user = ALL_USERS.find((u) => u.identifier === body?.['identifier'] && u.password === body['password']);
    if (user === undefined) {
      return problem(401, 'invalid_credentials', 'Credenciales inválidas o cuenta no disponible.');
    }
    const session = this.createSession(user, new Date().toISOString());
    if (user.mfa === 'enrollment-required' && !this.enrolled.has(user.id)) {
      const mfaEnrollmentToken = fakeJwt({ sub: user.id, scope: 'mfa_enrollment' });
      this.enrollmentTokens.set(mfaEnrollmentToken, user);
      return { status: 200, body: { sessionId: session.id, mfaRequired: true, mfaEnrollmentToken, memberships: [] } };
    }
    if (user.mfa !== 'none') {
      // W4-T7b: como el backend real, el desafío emite el token restringido
      // mfa_challenge ligado a la sesión; /mfa/verify lo exige como Bearer.
      const mfaChallengeToken = fakeJwt({ sub: user.id, scope: 'mfa_challenge', session_id: session.id });
      this.challengeTokens.set(mfaChallengeToken, session);
      return {
        status: 200,
        body: { sessionId: session.id, mfaRequired: true, mfaChallengeType: 'Totp', mfaChallengeToken, memberships: user.memberships }
      };
    }
    const refresh = this.issueRefreshToken(session);
    return {
      status: 200,
      cookie: refresh.cookie,
      body: {
        sessionId: session.id,
        ...this.issueAccessToken(session, null),
        refreshToken: refresh.value,
        mfaRequired: false,
        memberships: user.memberships
      }
    };
  }

  private enroll(bearer: string, body: Record<string, unknown> | undefined, problem: ProblemFactory): Reply {
    const user = this.enrollmentTokens.get(bearer);
    if (user === undefined || user.id !== body?.['userId']) {
      return problem(400, 'enrollment_token_invalid');
    }
    if (body['totpCode'] === undefined) {
      return { status: 200, body: { totpSecretBase32: TOTP_SEED, enrolled: false } };
    }
    if (body['totpCode'] !== TOTP_CODE) {
      return problem(400, 'totp_code_invalid', 'El código TOTP no es válido.');
    }
    this.enrolled.add(user.id);
    this.enrollmentTokens.delete(bearer);
    return { status: 200, body: { enrolled: true } };
  }

  private verifyMfa(bearer: string, body: Record<string, unknown> | undefined, problem: ProblemFactory): Reply {
    // Bearer obligatorio (contrato): token mfa_challenge de ESA sesión o un
    // access token vigente de la misma sesión (step-up, Doc 16 §3.3).
    const owner = this.challengeTokens.get(bearer) ?? this.accessTokens.get(bearer)?.session;
    if (owner === undefined || owner.id !== body?.['sessionId']) {
      return problem(401, 'session_invalid', 'La sesión no es válida.');
    }
    const session = this.sessions.find((s) => s.id === body['sessionId'] && s.isActive);
    if (session === undefined || body['code'] !== TOTP_CODE) {
      return problem(401, 'mfa_code_invalid', 'Código MFA incorrecto.');
    }
    session.mfaSatisfied = true;
    this.challengeTokens.delete(bearer);
    return {
      status: 200,
      cookie: this.issueRefreshToken(session).cookie,
      body: this.issueAccessToken(session, null)
    };
  }

  /** Rotación de un solo uso; el token renovado es global (sin empresa). */
  private refresh(request: IncomingMessage, problem: ProblemFactory): Reply {
    const value = /cmp_refresh=([^;]+)/.exec(request.headers.cookie ?? '')?.[1];
    if (value === undefined) {
      return problem(401, 'refresh_token_missing');
    }
    const session = this.refreshTokens.get(value);
    this.refreshTokens.delete(value);
    if (session === undefined || !session.isActive) {
      return problem(401, 'refresh_invalid');
    }
    const refresh = this.issueRefreshToken(session);
    return {
      status: 200,
      cookie: refresh.cookie,
      body: { ...this.issueAccessToken(session, null), refreshToken: refresh.value }
    };
  }

  private authenticated(
    method: string,
    url: URL,
    body: Record<string, unknown> | undefined,
    token: AccessToken,
    problem: ProblemFactory
  ): Reply {
    const { session } = token;
    const { user } = session;
    const path = url.pathname;
    const isPlatform = user.platformRole !== null;
    const ok = (payload: unknown): Reply => ({ status: 200, body: payload });
    /** Aislamiento por empresa (RLS): la plataforma ve todo. */
    const visible = <T extends { companyId: string }>(rows: T[]): T[] =>
      isPlatform ? rows : rows.filter((row) => row.companyId === token.companyId);

    switch (`${method} ${path}`) {
      case 'POST /api/v1/auth/select-context':
      case 'POST /api/v1/auth/switch-context': {
        const companyId = String(body?.['companyId']);
        if (body?.['sessionId'] !== session.id || !user.memberships.some((m) => m.companyId === companyId)) {
          return problem(403, 'membership_not_active');
        }
        if (companyId === COMPANY_STRONG_MFA && !session.mfaSatisfied) {
          return problem(403, 'mfa_step_up_required');
        }
        const issued = this.issueAccessToken(session, companyId);
        return ok({ ...issued, refreshToken: this.issueRefreshToken(session).value });
      }
      case 'POST /api/v1/auth/logout':
        session.isActive = false;
        return { status: 204, cookie: 'cmp_refresh=; Path=/api/v1/auth; Max-Age=0; HttpOnly; Secure; SameSite=Strict' };
      case 'GET /api/v1/sessions':
        return ok(
          this.sessions
            .filter((s) => s.user.id === user.id && s.user.id === url.searchParams.get('userId') && s.isActive)
            .map((s) => ({ sessionId: s.id, startedAtUtc: s.startedAtUtc, isActive: s.isActive }))
        );
      case 'GET /api/v1/billing-documents':
        return ok(visible(this.data.invoices));
      case 'GET /api/v1/licenses':
        return ok(visible(this.data.licenses));
      case 'GET /api/v1/privacy/consents':
        return ok(this.data.consents.filter((consent) => consent.userId === user.id));
      case 'GET /api/v1/privacy/requests':
        return ok(this.data.privacyRequests.filter((r) => isPlatform || r.userId === user.id));
      case 'POST /api/v1/privacy/requests': {
        const created = {
          requestId: uuidV7(),
          userId: user.id,
          requestType: body?.['requestType'] as 'Access',
          status: 'Submitted' as const,
          submittedAt: '2026-03-07T14:30:00Z',
          dueAt: '2026-04-06T14:30:00Z'
        };
        this.data.privacyRequests.push(created);
        return { status: 201, body: created };
      }
    }

    const sessionId = /^\/api\/v1\/sessions\/([^/]+)$/.exec(path)?.[1];
    if (method === 'DELETE' && sessionId !== undefined) {
      const target = this.sessions.find((s) => s.id === sessionId && s.user.id === user.id);
      if (target === undefined) {
        return problem(404, 'session_not_found');
      }
      target.isActive = false;
      return { status: 204 };
    }

    const companyId = /^\/api\/v1\/companies\/([^/]+)$/.exec(path)?.[1];
    if (method === 'GET' && companyId !== undefined) {
      const found = this.data.companies.find((c) => c.id === companyId && (isPlatform || c.id === token.companyId));
      return found !== undefined ? ok(found) : problem(404, 'not_found');
    }

    const document = /^\/api\/v1\/documents\/([^/]+)\/(content|download)$/.exec(path)?.[1];
    if (method === 'GET' && document !== undefined) {
      const owned = visible(this.data.invoices).some((invoice) => invoice.documentId === document);
      return owned ? { status: 200, pdf: INVOICE_PDF } : problem(404, 'not_found');
    }

    if (!isPlatform) {
      return problem(403, 'forbidden');
    }

    switch (`${method} ${path}`) {
      case 'GET /api/v1/companies':
        return ok(this.data.companies);
      case 'GET /api/v1/administration/dashboard':
        return ok(this.data.dashboard);
      case 'GET /api/v1/security-incidents':
        return ok(this.data.incidents);
      case 'GET /api/v1/audit/entries': {
        const items = this.data.auditEntries;
        return ok({ items, page: 1, pageSize: 50, totalCount: items.length });
      }
    }

    const voidId = /^\/api\/v1\/billing-documents\/([^/]+)\/void$/.exec(path)?.[1];
    const invoice = this.data.invoices.find((row) => row.id === voidId);
    if (method === 'POST' && invoice !== undefined) {
      if (user.platformRole !== 'CMP Admin Full') {
        return problem(403, 'forbidden');
      }
      if (invoice.status === 'Paid' && body?.['specialAdministrativeConfirmation'] !== true) {
        return problem(409, 'special_confirmation_required');
      }
      invoice.status = 'Anulada';
      return { status: 200 };
    }

    this.violations.push(`${method} ${path}: operación no implementada en el doble del API`);
    return problem(404, 'not_found');
  }

  private issueAccessToken(session: Session, companyId: string | null): { accessToken: string; expiresAtUtc: string } {
    const membership = session.user.memberships.find((m) => m.companyId === companyId);
    // Sin contexto de empresa el backend emite el rol genérico "PlatformUser".
    const role = session.user.platformRole ?? membership?.role ?? 'PlatformUser';
    const accessToken = fakeJwt({
      sub: session.user.id,
      jti: randomUUID(),
      session_id: session.id,
      role,
      ...(membership !== undefined ? { company_id: companyId, membership_id: membership.membershipId } : {})
    });
    this.accessTokens.set(accessToken, { session, companyId, role, expired: false });
    return { accessToken, expiresAtUtc: new Date(Date.now() + 600_000).toISOString() };
  }

  private issueRefreshToken(session: Session): { value: string; cookie: string } {
    const value = randomUUID();
    this.refreshTokens.set(value, session);
    return { value, cookie: `cmp_refresh=${value}; Path=/api/v1/auth; HttpOnly; Secure; SameSite=Strict` };
  }
}

type ProblemFactory = (status: number, code: string, detail?: string) => Reply;

/** JWT sin firma válida: la SPA solo lee los claims. */
function fakeJwt(claims: Record<string, unknown>): string {
  const encode = (value: unknown): string => Buffer.from(JSON.stringify(value)).toString('base64url');
  return `${encode({ alg: 'none' })}.${encode(claims)}.e2e`;
}

function uuidV7(): string {
  return randomUUID().replace(/^(.{14})4/, '$17');
}
