import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// ponytail: no dev server or /api proxy yet; build and reload the page. Add when hot reload is worth the Origin setup.
export default defineConfig({
  plugins: [react()],
  build: { outDir: '../wwwroot', emptyOutDir: true },
})
