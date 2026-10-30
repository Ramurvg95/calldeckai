// Adds DOM matchers such as toBeInTheDocument() to Vitest's expect, runs the fake API, and resets everything between
// tests so no handler, session or rendered component leaks from one test into the next.
import '@testing-library/jest-dom/vitest'
import { cleanup } from '@testing-library/react'
import { afterAll, afterEach, beforeAll } from 'vitest'
import { server } from './server.ts'

beforeAll(() => server.listen({ onUnhandledFrame: 'error' }))

afterEach(() => {
  cleanup()
  server.resetHandlers()
  // Node-environment tests (for example the build scripts') have no browser storage.
  globalThis.sessionStorage?.clear()
})

afterAll(() => server.close())
