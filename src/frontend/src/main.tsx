import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';

// Punto de entrada del frontend administrativo CMP (Doc 16 §2).
// El shell de aplicación (app/) se implementa en las Waves 1-4.
function App() {
  return (
    <main>
      <h1>CMP — Central Management Platform</h1>
      <p>Frontend administrativo. Scaffolding base (W0-T6).</p>
    </main>
  );
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>
);
