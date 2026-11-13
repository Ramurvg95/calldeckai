import { RouterProvider, type createBrowserRouter } from 'react-router'
import { AuthContext, type AuthState } from './auth/context.ts'
import { SessionProvider } from './session/SessionProvider.tsx'

type Router = ReturnType<typeof createBrowserRouter>

const noHostedSignIn: AuthState = { config: null, redirect: (url) => window.location.assign(url) }

/**
 * The dashboard. The router is passed in, so tests can start at any page with a memory router; `auth` is the hosted
 * sign-in when this build has a /config.json (the AWS pilot).
 */
export function App({ router, auth = noHostedSignIn }: { router: Router; auth?: AuthState }) {
  return (
    <AuthContext.Provider value={auth}>
      <SessionProvider>
        <RouterProvider router={router} />
      </SessionProvider>
    </AuthContext.Provider>
  )
}
