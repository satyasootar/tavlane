import path from 'node:path'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'
import { docsForAI } from './markdown.ts'

export default defineConfig({
  base: './',
  plugins: [react(), tailwindcss(), docsForAI()],
  resolve: { alias: { '@': path.resolve(__dirname, './src') } },
  build: { rollupOptions: { input: ['index.html', 'privacy.html', 'docs.html'] } },
  // The README's pictures in ../assets are the site's pictures too.
  server: { fs: { allow: ['..'] } },
})
