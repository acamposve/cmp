import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import App from './app/App';

// Punto de entrada del frontend administrativo CMP (Doc 16 §2).
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>
);
