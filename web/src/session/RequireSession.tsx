import { Navigate, Outlet, useLocation } from 'react-router'
import type { SignInRedirectState } from '../api/context.ts'
import { useSession } from './context.ts'

/** Renders the protected pages only with a session; otherwise sends the user to sign-in without fetching anything. */
export function RequireSession() {
  const { session } = useSession()
  const location = useLocation()

  if (!session) {
    // With the query string, so a join link's code survives signing in.
    const state: SignInRedirectState = { from: location.pathname + location.search }
    return <Navigate to="/sign-in" replace state={state} />
  }

  return <Outlet />
}
