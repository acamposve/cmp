import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Frontend administrativo CMP (Doc 16 §2). Vite + React 19 + TS estricto.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      // Proxy al API local (docker-compose, Doc 15 §3).
      '/api': process.env['CMP_API_URL'] ?? 'http://localhost:8080'
    }
  },
  build: {
    outDir: 'dist',
    sourcemap: true
  }
});
