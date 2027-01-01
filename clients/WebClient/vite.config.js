import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Nginx owns routing to Identity, Community, Messaging and optional Media.
export function gatewayProxy(gateway = 'http://127.0.0.1:3000') {
  return {
    '/api': gateway,
    '/hubs': { target: gateway, ws: true },
    '/swagger': gateway,
  }
}

export default defineConfig({
  plugins: [react()],
  server: {
    host: 'localhost',
    port: 5173,
    strictPort: true,
    proxy: gatewayProxy(process.env.SCDC_DEV_API_TARGET),
  },
})
