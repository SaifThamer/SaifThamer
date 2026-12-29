import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const target = 'https://localhost:8443'
export default defineConfig({
  plugins: [react()],
  build: { outDir: '../backend/Dms.Api/wwwroot', emptyOutDir: true, chunkSizeWarningLimit: 1200, assetsInlineLimit: 0 },
  server: { proxy: { '/api': { target, secure: false, changeOrigin: true }, '/hub': { target, secure: false, ws: true, changeOrigin: true } } },
})
