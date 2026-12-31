import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig(({ command, mode, isPreview }) => {
  // These server-only variables contain paths, never Microsoft credentials.
  const environment = loadEnv(mode, fileURLToPath(new URL('.', import.meta.url)), 'CANDLEFORGE_');
  const certificate = environment.CANDLEFORGE_HTTPS_CERT_FILE;
  const key = environment.CANDLEFORGE_HTTPS_KEY_FILE;
  const useHttps = command === 'serve' && !isPreview && Boolean(certificate || key);
  if (useHttps && (!certificate || !key)) {
    throw new Error('Set both CANDLEFORGE_HTTPS_CERT_FILE and CANDLEFORGE_HTTPS_KEY_FILE for local HTTPS.');
  }

  return {
    plugins: [react()],
    server: {
      host: 'localhost',
      port: 5173,
      strictPort: true,
      https: useHttps ? { cert: readFileSync(certificate), key: readFileSync(key) } : undefined,
      proxy: {
        '/api': {
          target: 'http://127.0.0.1:5080',
          configure(proxy) {
            // Overwrite incoming headers: only this loopback proxy terminates browser TLS.
            proxy.on('proxyReq', (request, incoming) => {
              request.setHeader('X-Forwarded-Proto', useHttps ? 'https' : 'http');
              request.setHeader('X-Forwarded-For', incoming.socket.remoteAddress ?? '127.0.0.1');
            });
          },
        },
      },
    },
    preview: {
      host: 'localhost',
      port: 4173,
      strictPort: true,
    },
  };
});
