/**
 * Bootstrap de la SPA (Doc 16 §2.2): providers (QueryClient, Session) y
 * rutas raíz con guardas por portal. Los dos portales comparten shared/.
 */
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthClient } from '../shared/auth/authClient';
import { SessionProvider, useSession } from '../shared/auth/sessionContext';
import { ForbiddenView, LoginView, SelectCompanyView } from './LoginView';
import { FORBIDDEN_PATH, RequirePortal } from './RequireAuth';
import {
  PlatformAudit,
  PlatformCompanies,
  PlatformDashboard,
  PlatformInvoices,
  PlatformIntegrations,
  PlatformIncidents,
  PlatformLayout,
  PlatformPrivacy,
  PlatformProducts,
  PlatformSubscriptions
} from '../app-platform/PlatformViews';
import {
  CompanyDashboard,
  CompanyDocuments,
  CompanyLayout,
  CompanyLicenses,
  CompanyProfile,
  CompanyUsers,
  CompanyInvoices
} from '../app-company/CompanyViews';

/** Cliente HTTP de sesión compartido por toda la SPA. */
const authClient = new AuthClient({
  onSessionExpired: () => {
    // La expiración de sesión redirige al login (Doc 16 §3.1 regla 3).
    window.location.assign('/login');
  }
});

/** QueryClient con reintentos con backoff (Doc 16 §3.4: 429/5xx → reintento). */
const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 2,
      refetchOnWindowFocus: false
    }
  }
});

/** Redirige al portal del contexto activo tras autenticarse. */
function PortalRedirect(): React.JSX.Element {
  const { portal } = useSession();
  if (portal === 'platform') {
    return <Navigate to="/plataforma" replace />;
  }
  if (portal === 'company') {
    return <Navigate to="/empresa" replace />;
  }
  return <Navigate to="/login" replace />;
}

/** Rutas de la SPA (Doc 16 §2.2): portales separados con guardas por rol. */
function AppRoutes(): React.JSX.Element {
  return (
    <Routes>
      <Route path="/login" element={<LoginView />} />
      <Route path="/seleccionar-empresa" element={<SelectCompanyView />} />
      <Route path={FORBIDDEN_PATH} element={<ForbiddenView />} />

      <Route
        path="/plataforma"
        element={
          <RequirePortal portal="platform">
            <PlatformLayout />
          </RequirePortal>
        }
      >
        <Route index element={<PlatformDashboard />} />
        <Route path="empresas" element={<PlatformCompanies />} />
        <Route path="productos" element={<PlatformProducts />} />
        <Route path="suscripciones" element={<PlatformSubscriptions />} />
        <Route path="facturas" element={<PlatformInvoices />} />
        <Route path="integraciones" element={<PlatformIntegrations />} />
        <Route path="auditoria" element={<PlatformAudit />} />
        <Route path="incidentes" element={<PlatformIncidents />} />
        <Route path="privacidad" element={<PlatformPrivacy />} />
      </Route>

      <Route
        path="/empresa"
        element={
          <RequirePortal portal="company">
            <CompanyLayout />
          </RequirePortal>
        }
      >
        <Route index element={<CompanyDashboard />} />
        <Route path="perfil" element={<CompanyProfile />} />
        <Route path="facturas" element={<CompanyInvoices />} />
        <Route path="licencias" element={<CompanyLicenses />} />
        <Route path="documentos" element={<CompanyDocuments />} />
        <Route path="usuarios" element={<CompanyUsers />} />
      </Route>

      <Route path="/" element={<PortalRedirect />} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

/** Componente raíz: providers + rutas. */
export default function App(): React.JSX.Element {
  return (
    <QueryClientProvider client={queryClient}>
      <SessionProvider client={authClient}>
        <BrowserRouter>
          <AppRoutes />
        </BrowserRouter>
      </SessionProvider>
    </QueryClientProvider>
  );
}
