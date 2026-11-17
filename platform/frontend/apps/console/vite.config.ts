import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';
import process from 'node:process';

const apiTarget = process.env.IOT_API_PROXY_TARGET ?? 'http://127.0.0.1:5080';

export default defineConfig({
  plugins: [react()],
  server: {
    strictPort: true,
    proxy: {
      '/api': {
        target: apiTarget,
        changeOrigin: true,
      },
      '/health': {
        target: apiTarget,
        changeOrigin: true,
      },
      '/hubs': {
        target: apiTarget,
        changeOrigin: true,
        ws: true,
      },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: true,
  },
});
