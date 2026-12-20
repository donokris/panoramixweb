import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// En desarrollo (npm run dev) se pasan /api y /hubs al motor en 5080.
// Al compilar (npm run build) el resultado va a wwwroot del motor, que lo sirve.
export default defineConfig({
  plugins: [vue()],
  build: { outDir: '../Panoramix.Engine/wwwroot', emptyOutDir: true },
  server: {
    proxy: {
      '/api': 'http://127.0.0.1:5080',
      '/hubs': { target: 'http://127.0.0.1:5080', ws: true },
    },
  },
})
