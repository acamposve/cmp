/**
 * Bootstrap de la SPA (Doc 16 §2.2): providers (QueryClient, Session) y
 * rutas raíz con guardas por portal. Los dos portales comparten shared/.
 */
import { useEffect, useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthClient } from '../shared/auth/authClient';
import { SessionProvider, useSession } from '../shared/auth/sessionContext';
import { ForbiddenView, LoginView, SelectCompanyView } from './LoginView';
import { FORBIDDEN_PATH, RequirePortal } from './RequireAuth';
import { MyPrivacyView, MySessionsView } from '../shared/components/SelfServiceViews';
import { common } from '../shared/i18n-es/messages';
import {
  PlatformAudit,
  PlatformCompanies,
  PlatformDashboard,
  PlatformInvoices,
  PlatformIncidents,
  PlatformLayout,
  PlatformPrivacy,
  PendingView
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
        <Route index element={<PlatformDashboard client={authClient} />} />
        <Route path="empresas" element={<PlatformCompanies client={authClient} />} />
        <Route path="productos" element={<PendingView title="Productos y módulos" />} />
        <Route path="suscripciones" element={<PendingView title="Suscripciones y licencias" />} />
        <Route path="facturas" element={<PlatformInvoices client={authClient} />} />
        <Route path="integraciones" element={<PendingView title="Integraciones" />} />
        <Route path="auditoria" element={<PlatformAudit client={authClient} />} />
        <Route path="incidentes" element={<PlatformIncidents client={authClient} />} />
        <Route path="privacidad" element={<PlatformPrivacy client={authClient} />} />
        <Route path="mis-sesiones" element={<MySessionsView client={authClient} />} />
        <Route path="mi-privacidad" element={<MyPrivacyView client={authClient} />} />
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
        <Route path="perfil" element={<CompanyProfile client={authClient} />} />
        <Route path="facturas" element={<CompanyInvoices client={authClient} />} />
        <Route path="licencias" element={<CompanyLicenses client={authClient} />} />
        <Route path="documentos" element={<CompanyDocuments client={authClient} />} />
        <Route path="usuarios" element={<CompanyUsers client={authClient} />} />
        <Route path="mis-sesiones" element={<MySessionsView client={authClient} />} />
        <Route path="mi-privacidad" element={<MyPrivacyView client={authClient} />} />
      </Route>

      <Route path="/" element={<PortalRedirect />} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

/** Componente raíz: providers + rutas. */
export default function App(): React.JSX.Element {
  const [ready, setReady] = useState(false);

  // Al cargar la página el token en memoria no existe: se renueva con la cookie
  // HttpOnly antes de la primera petición (Doc 16 §3.1 regla 2).
  useEffect(() => {
    void authClient.restoreSession().finally(() => setReady(true));
  }, []);

  if (!ready) {
    return <p role="status">{common.loading}</p>;
  }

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
