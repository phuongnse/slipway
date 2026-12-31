import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [react()],
  // The server puts a new code here in each answer, and allows only styles that name it: src/Server/Screen.cs.
  html: { cspNonce: 'STYLE-CODE' },
  // In kB. Ant Design is most of it, and a browser loads that once.
  build: { chunkSizeWarningLimit: 1500 },
})
