import { RouterProvider, type createBrowserRouter } from 'react-router'
import { SessionProvider } from './session/SessionProvider.tsx'

type Router = ReturnType<typeof createBrowserRouter>

/** The dashboard. The router is passed in, so tests can start at any page with a memory router. */
export function App({ router }: { router: Router }) {
  return (
    <SessionProvider>
      <RouterProvider router={router} />
    </SessionProvider>
  )
}
