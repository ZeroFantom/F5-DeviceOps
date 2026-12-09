import { defineConfig } from 'vite';
export default defineConfig({
  base: '/react/',
  build: { outDir: 'dist', emptyOutDir: true, sourcemap: false },
  esbuild: { jsx: 'automatic' },
  server: { host: '127.0.0.1', strictPort: true, proxy: { '/api': 'http://127.0.0.1:5275' } }
});
