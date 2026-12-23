/**
 * Datos sintéticos deterministas (Doc 17 §3.2): UUID v7 fijos, UTC estricto y
 * sin PII real. Cada prueba parte de una copia nueva (`createSeed`).
 */
import type { components } from '../../src/shared/api/schema';

type Schemas = components['schemas'];

/** UUID v7 sintético y fijo a partir de un número. */
const id = (n: number): string => `01980000-0000-7000-8000-${n.toString(16).padStart(12, '0')}`;

export const COMPANY_A = id(0xa1);
export const COMPANY_B = id(0xb1);
/** Empresa cuya política exige un nivel de MFA superior (Doc 04 §3.2). */
export const COMPANY_STRONG_MFA = id(0xc1);

export const INVOICE_DOCUMENT = id(0xd1);
export const PAID_INVOICE = id(0xf2);

/** Código TOTP aceptado por el doble del API y semilla ficticia de inscripción. */
export const TOTP_CODE = '654321';
export const TOTP_SEED = 'SEMILLASINTETICA';

export interface SeedUser {
  id: string;
  identifier: string;
  password: string;
  /** Rol de plataforma; null para usuarios de empresa. */
  platformRole: string | null;
  mfa: 'none' | 'totp' | 'enrollment-required';
  memberships: Schemas['MembershipOption'][];
}

const membership = (n: number, companyId: string): Schemas['MembershipOption'] => ({
  membershipId: id(n),
  companyId,
  role: 'Company Administrator'
});

const user = (n: number, name: string, rest: Omit<SeedUser, 'id' | 'identifier' | 'password'>): SeedUser => ({
  id: id(n),
  identifier: `${name}@cmp.example`,
  password: `sintetica-${name}`,
  ...rest
});

export const USERS = {
  platformAdmin: user(1, 'admin', { platformRole: 'CMP Admin Full', mfa: 'totp', memberships: [] }),
  platformOperator: user(2, 'operador', { platformRole: 'CMP Admin Operational', mfa: 'totp', memberships: [] }),
  newPlatformAdmin: user(3, 'nuevo', {
    platformRole: 'CMP Admin Full',
    mfa: 'enrollment-required',
    memberships: []
  }),
  singleCompany: user(4, 'empresa', { platformRole: null, mfa: 'none', memberships: [membership(0x41, COMPANY_A)] }),
  multiCompany: user(5, 'multi', {
    platformRole: null,
    mfa: 'none',
    memberships: [membership(0x51, COMPANY_A), membership(0x52, COMPANY_B)]
  }),
  strongMfaCompany: user(6, 'reforzada', {
    platformRole: null,
    mfa: 'none',
    memberships: [membership(0x61, COMPANY_A), membership(0x62, COMPANY_STRONG_MFA)]
  })
} satisfies Record<string, SeedUser>;

const company = (companyId: string, legalName: string): Schemas['CompanyResponse'] => ({
  id: companyId,
  taxIdentification: 'SINTETICO-1',
  legalName,
  tradeName: legalName,
  country: 'UY',
  address: 'Dirección sintética 1',
  phone: '000000000',
  contactEmail: 'contacto@cmp.example',
  status: 'Active',
  registeredAtUtc: '2026-01-15T12:00:00Z'
});

const invoice = (
  n: number,
  companyId: string,
  externalDocumentRef: string,
  issuedAt: string,
  status: 'Pending' | 'Paid'
): Schemas['InvoiceSummary'] & { documentId?: string } => ({
  id: id(n),
  companyId,
  externalDocumentRef,
  issuedAt,
  dueAt: '2026-04-07T14:30:00Z',
  status,
  items: []
});

/** Estado inicial del doble del API; mutable y exclusivo de cada prueba. */
export function createSeed() {
  const consent: Schemas['ConsentResponse'] = {
    consentId: id(0x201),
    userId: USERS.singleCompany.id,
    purpose: 'Comunicaciones operativas',
    legalBasis: 'Consent',
    textVersion: 'v1.0',
    grantedAt: '2026-02-01T12:00:00Z',
    status: 'Active'
  };
  const auditEntry: Schemas['AuditEntry'] = {
    id: id(0x301),
    sequenceNumber: 1,
    occurredAt: '2026-03-07T14:30:00Z',
    category: 'Identity',
    actorType: 'User',
    actorId: USERS.singleCompany.id,
    operation: 'UserLoggedIn',
    entity: 'UserSession',
    entityId: id(0x302),
    originHost: 'e2e',
    correlationId: id(0x303),
    previousHash: '0'.repeat(64),
    entryHash: '1'.repeat(64)
  };
  const incident: Schemas['SecurityIncidentResponse'] = {
    id: id(0x401),
    title: 'Patrón de acceso anómalo',
    severity: 'Medium',
    status: 'Detectado',
    source: 'AutomatedDetection',
    detectedAt: '2026-03-07T14:30:00Z',
    timeline: [],
    actionsTaken: [],
    evidenceDocumentIds: []
  };
  const dashboard: Schemas['DashboardSummaryResponse'] = {
    activeCompanies: 1234,
    suspendedCompanies: 2,
    registeredInvoices: 1234567,
    pendingInvoices: 5,
    overdueInvoices: 1,
    activeSubscriptions: 40,
    activeLicenses: 38,
    activeModules: 12,
    totalUsers: 310,
    companiesOverUserQuota: 0,
    activeIntegrations: 4,
    eventsDelivered: 900,
    eventsPending: 3,
    deadLetterCount: 0
  };
  const license: Schemas['LicenseSummary'] = {
    id: id(0x501),
    companyId: COMPANY_A,
    subscriptionId: id(0x502),
    productId: id(0x503),
    status: 'Active',
    issuedAt: '2026-01-15T12:00:00Z'
  };
  return {
    companies: [
      company(COMPANY_A, 'Empresa Alfa'),
      company(COMPANY_B, 'Empresa Beta'),
      company(COMPANY_STRONG_MFA, 'Empresa Gamma')
    ],
    invoices: [
      { ...invoice(0xf1, COMPANY_A, 'FAC-A-001', '2026-03-07T14:30:00Z', 'Pending'), documentId: INVOICE_DOCUMENT },
      invoice(0xf2, COMPANY_A, 'FAC-A-002', '2026-03-10T14:30:00Z', 'Paid'),
      // 01:00 UTC del 8 de marzo es todavía 7 de marzo en la zona comercial.
      invoice(0xf3, COMPANY_B, 'FAC-B-001', '2026-03-08T01:00:00Z', 'Pending')
    ],
    licenses: [license],
    consents: [consent],
    privacyRequests: [] as Schemas['DataSubjectRequestResponse'][],
    auditEntries: [auditEntry],
    incidents: [incident],
    dashboard
  };
}

export type Seed = ReturnType<typeof createSeed>;

/**
 * PDF de dos páginas: la primera vertical (200×400 pt) y la segunda apaisada
 * (400×200 pt), para comprobar qué página se está mostrando por su tamaño.
 */
export const INVOICE_PDF: Buffer = buildPdf([
  [200, 400],
  [400, 200]
]);

function buildPdf(pages: Array<[number, number]>): Buffer {
  const kids = pages.map((_, index) => `${index + 3} 0 R`).join(' ');
  const objects = [
    '<< /Type /Catalog /Pages 2 0 R >>',
    `<< /Type /Pages /Kids [${kids}] /Count ${pages.length} >>`,
    ...pages.map(([width, height]) => `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${width} ${height}] >>`)
  ];
  let body = '%PDF-1.4\n';
  const offsets = objects.map((content, index) => {
    const offset = body.length;
    body += `${index + 1} 0 obj\n${content}\nendobj\n`;
    return offset;
  });
  const xref = body.length;
  const rows = offsets.map((offset) => `${String(offset).padStart(10, '0')} 00000 n \n`).join('');
  body +=
    `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n${rows}` +
    `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  return Buffer.from(body, 'latin1');
}
