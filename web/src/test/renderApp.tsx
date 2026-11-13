import { render } from '@testing-library/react'
import { createMemoryRouter } from 'react-router'
import { App } from '../App.tsx'
import type { AuthState } from '../auth/context.ts'
import { routes } from '../routes.tsx'
import { saveSession, type Session } from '../session/session.ts'

/** Renders the whole dashboard at a path, optionally already signed in. Returns the router to inspect navigation. */
export function renderApp(path: string, session?: Session, auth?: AuthState) {
  if (session) {
    saveSession(session)
  }

  const router = createMemoryRouter(routes, { initialEntries: [path] })
  return { router, ...render(<App router={router} auth={auth} />) }
}
