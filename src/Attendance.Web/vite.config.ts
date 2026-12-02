import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Same origin as the API: in development Vite proxies /api to the API (HTTPS, .NET dev certificate);
// `npm run build` writes the app into the API's wwwroot, and the API serves it next to /api.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target: 'https://localhost:7093', secure: false },
    },
  },
  build: {
    outDir: '../Attendance.Api/wwwroot',
    emptyOutDir: true,
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
  },
});
