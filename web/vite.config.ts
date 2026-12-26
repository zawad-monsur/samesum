import { existsSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const paid = fileURLToPath(new URL('../switch/web/LiveView.tsx', import.meta.url))
const none = fileURLToPath(new URL('./src/NoSwitch.tsx', import.meta.url))

export default defineConfig({
  plugins: [react()],
  resolve: { alias: { '@switch': existsSync(paid) ? paid : none }, dedupe: ['react', 'react-dom'] },
  build: { outDir: '../src/Samesum.App/wwwroot', emptyOutDir: true, assetsInlineLimit: 0, chunkSizeWarningLimit: 1500 },
  // The server refuses requests whose Origin is not its own address.
  server: { proxy: { '/api': { target: 'http://localhost:5210', changeOrigin: true, headers: { origin: 'http://localhost:5210' } } } },
})
