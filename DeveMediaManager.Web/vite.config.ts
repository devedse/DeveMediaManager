import { fileURLToPath } from 'node:url'
import vue from '@vitejs/plugin-vue'
import vuetify from 'vite-plugin-vuetify'
import { defineConfig } from 'vitest/config'

// Aspire passes the address of the API; without Aspire it is the one from launchSettings.json.
const api = process.env.services__api__http__0 ?? 'http://localhost:5210'

export default defineConfig({
  plugins: [vue(), vuetify()],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  test: { include: ['src/**/*.test.ts'] },
  server: { port: Number(process.env.PORT) || 5173, proxy: { '/api': api } },
})
