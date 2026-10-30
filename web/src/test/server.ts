import { setupServer } from 'msw/node'

/**
 * The fake API for tests (Mock Service Worker). Each test registers the handlers it needs with server.use(); any
 * request without a handler fails the test, so a page can never silently call an endpoint nobody expected.
 */
export const server = setupServer()
