import { useMemo } from 'react'
import { Outlet, useLocation, useNavigate } from 'react-router'
import { useSession } from '../session/context.ts'
import { createApiClient } from './client.ts'
import { ApiContext, type SignInRedirectState } from './context.ts'

/**
 * The root route: provides the API client. Any 401 from the API ends the session and sends the user to sign-in,
 * from whichever page made the request (dashboard-web spec, "Expired session").
 */
export function ApiProvider() {
  const navigate = useNavigate()
  const { pathname, search } = useLocation()
  const { session, signOut } = useSession()

  // Rebuilt when the session or page changes (it is only a few closures), so every request uses the current session.
  const client = useMemo(
    () =>
      createApiClient({
        getSession: () => session,
        onUnauthorized: () => {
          // The session records why it ended, so the sign-in page can say so whichever redirect lands first
          // (this one, or the session guard's once the session is gone).
          signOut('expired')
          const state: SignInRedirectState = { from: pathname + search }
          void navigate('/sign-in', { replace: true, state })
        },
      }),
    [session, signOut, navigate, pathname, search],
  )

  return (
    <ApiContext.Provider value={client}>
      <Outlet />
    </ApiContext.Provider>
  )
}
