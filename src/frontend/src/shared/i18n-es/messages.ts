/**
 * Catálogo de textos en español (Doc 16 §4.1, constitution §23.1).
 * Interfaz EXCLUSIVAMENTE en español; sin motor i18n multi-idioma inicial.
 * Módulos TypeScript tipados; la estructura permite futura internacionalización.
 */

/** Textos de la barra de aplicación y navegación común. */
export const common = {
  appName: 'CMP — Central Management Platform',
  loading: 'Cargando…',
  retry: 'Reintentar',
  accept: 'Aceptar',
  cancel: 'Cancelar',
  close: 'Cerrar',
  save: 'Guardar',
  logout: 'Cerrar sesión',
  search: 'Buscar',
  noResults: 'Sin resultados',
  errorTitle: 'Se produjo un error',
  correlationId: 'Identificador de correlación',
  copyCorrelationId: 'Copiar identificador de correlación',
  permissionsTitle: 'Sin permisos',
  permissionsMessage:
    'No tiene permisos para acceder a esta sección. Si cree que es un error, contacte al administrador de la plataforma.',
  sessionExpired: 'Su sesión expiró. Inicie sesión nuevamente.',
  pdfViewerTitle: 'Documento',
  download: 'Descargar',
  switchCompany: 'Cambiar de empresa'
} as const;

/** Textos del Portal de Plataforma (CMP Admin / Privacy Admin). */
export const platform = {
  portalName: 'Portal de Plataforma',
  dashboard: 'Dashboard operativo',
  companies: 'Empresas',
  products: 'Productos y módulos',
  subscriptions: 'Suscripciones y licencias',
  invoices: 'Facturas',
  integrations: 'Integraciones',
  audit: 'Auditoría',
  incidents: 'Incidentes de seguridad',
  privacy: 'Privacidad',
  notifications: 'Notificaciones',
  events: 'Eventos',
  workerHealth: 'Estado del Worker'
} as const;

/** Textos del Portal de Empresa (Company Admin / usuarios). */
export const company = {
  portalName: 'Portal de Empresa',
  dashboard: 'Resumen de su empresa',
  profile: 'Perfil de la empresa',
  invoices: 'Facturas',
  licenses: 'Licencias',
  documents: 'Documentos',
  users: 'Usuarios',
  mySessions: 'Mis sesiones',
  myConsents: 'Mis consentimientos',
  privacyRequests: 'Mis solicitudes de privacidad'
} as const;

/** Etiquetas de los contadores del dashboard (DashboardSummaryResponse). */
export const dashboardCounters: Record<string, string> = {
  activeCompanies: 'Empresas activas',
  suspendedCompanies: 'Empresas suspendidas',
  registeredInvoices: 'Facturas registradas',
  pendingInvoices: 'Facturas pendientes',
  overdueInvoices: 'Facturas vencidas',
  activeSubscriptions: 'Suscripciones activas',
  activeLicenses: 'Licencias activas',
  activeModules: 'Módulos activos',
  totalUsers: 'Usuarios totales',
  companiesOverUserQuota: 'Empresas sobre la cuota de usuarios',
  activeIntegrations: 'Integraciones activas',
  eventsDelivered: 'Eventos entregados',
  eventsPending: 'Eventos pendientes',
  deadLetterCount: 'Eventos en Dead Letter'
};

/** Textos de la anulación de facturas (Doc 08 §2.3, Doc 16 §3.3). */
export const voidInvoice = {
  action: 'Anular',
  title: 'Anular factura',
  reason: 'Motivo de la anulación',
  submit: 'Continuar con la anulación'
} as const;

/** Textos del visor PDF (Doc 16 §4.3). */
export const pdfViewer = {
  previousPage: 'Página anterior',
  nextPage: 'Página siguiente',
  page: 'Ir a la página',
  pageOf: (page: number, total: number): string => `Página ${page} de ${total}`,
  zoom: 'Nivel de zoom',
  zoomIn: 'Acercar',
  zoomOut: 'Alejar',
  fitPage: 'Ajustar a página'
} as const;

/** Textos del autoservicio de sesiones y privacidad (Doc 16 §2.3 regla 4). */
export const selfService = {
  privacyTitle: 'Mi privacidad',
  startedAt: 'Inicio',
  actions: 'Acciones',
  currentSession: 'Sesión actual',
  closeSession: 'Cerrar esta sesión',
  closeOtherSessions: 'Cerrar las demás sesiones',
  purpose: 'Finalidad',
  textVersion: 'Versión del texto',
  status: 'Estado',
  grantedAt: 'Otorgado',
  requestType: 'Tipo de solicitud',
  submittedAt: 'Presentada',
  dueAt: 'Vence',
  requestAccess: 'Solicitar acceso a mis datos',
  requestSubmitted: 'Su solicitud de acceso fue presentada.'
} as const;

/** Textos de autenticación. */
export const auth = {
  loginTitle: 'Iniciar sesión',
  identifierLabel: 'Usuario o correo electrónico',
  passwordLabel: 'Contraseña',
  loginButton: 'Ingresar',
  loginError: 'Credenciales inválidas. Verifique e intente nuevamente.',
  selectCompanyTitle: 'Seleccione la empresa de trabajo',
  selectCompanyMessage: 'Su usuario tiene acceso a varias empresas. Elija con cuál desea trabajar.',
  continueButton: 'Continuar',
  loggingIn: 'Verificando credenciales…',
  mfaTitle: 'Verificación en dos pasos',
  mfaMessage: 'Su cuenta está protegida con verificación adicional. Ingrese el código de su factor configurado.',
  mfaEnrollmentMessage:
    'Su rol exige verificación en dos pasos obligatoria. Debe inscribir un factor MFA antes de continuar.',
  mfaEnrollmentTitle: 'Configurar verificación en dos pasos',
  mfaEnrollmentStart: 'Configurar aplicación autenticadora',
  mfaEnrollmentSecret: 'Clave para su aplicación autenticadora',
  mfaEnrollmentConfirm: 'Confirmar inscripción',
  mfaEnrollmentDone: 'Factor inscrito. Inicie sesión nuevamente para verificarlo.',
  mfaCodeLabel: 'Código de verificación',
  mfaVerifyButton: 'Verificar código',
  stepUpTitle: 'Confirmación adicional requerida',
  stepUpMessage:
    'Esta operación es crítica y requiere una verificación adicional de su identidad (Doc 16 §3.3).',
  stepUpConfirm: 'Confirmar operación'
} as const;

/** Textos de errores de red y sesión. */
export const errors = {
  network: 'No se pudo comunicar con el servidor. Verifique su conexión e intente nuevamente.',
  forbidden: 'No tiene permisos para realizar esta operación.',
  unauthorized: 'Su sesión expiró o no es válida. Inicie sesión nuevamente.',
  tooManyRequests: 'Demasiadas solicitudes. Reintente en unos segundos.',
  serverError: 'Ocurrió un error interno. Si el problema persiste, contacte a soporte.'
} as const;
