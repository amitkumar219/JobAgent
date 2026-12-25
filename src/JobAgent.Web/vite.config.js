import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  // The API serves the built files, so one command runs the whole app.
  build: { outDir: '../JobAgent.Api/wwwroot', emptyOutDir: true },
  server: { proxy: { '/api': 'http://localhost:5210' } },
})
