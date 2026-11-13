import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// The dashboard calls the API at /api; in development Vite forwards that to the local backend, so the browser sees
// one origin and needs no CORS (docs/local-development.md, section 3).
export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://127.0.0.1:5099',
    },
  },
  build: {
    sourcemap: false,
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    // At most 6 test files at once: with one per core (19 here), WSL ran out of time slices and timing-based checks
    // missed their deadlines at random (seen 2026-11-13, also without any change). The .NET suite has the same cap.
    maxWorkers: 6,
    // Only the theme file is processed, so the contrast test can read the tokens (dashboard-redesign task 1.1).
    css: { include: [/index\.css/] },
    restoreMocks: true,
    // Times shown without a business time zone (the admin area) use the browser's; pinned so tests mean the same everywhere.
    env: { TZ: 'UTC' },
  },
})
