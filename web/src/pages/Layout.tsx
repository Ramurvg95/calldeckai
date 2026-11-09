import { useEffect, useState } from 'react'
import { Link, Outlet, useNavigate } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { Me } from '../api/types.ts'
import { BusinessContext } from '../business/context.ts'
import { useSession } from '../session/context.ts'

type MeState = { status: 'loading' } | { status: 'ready'; me: Me } | { status: 'error'; message: string }

/** The signed-in frame: loads the business once (name and time zone), then shows the header and the page. */
export function Layout() {
  const api = useApi()
  const { signOut } = useSession()
  const navigate = useNavigate()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<MeState>({ status: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    api.getMe({ signal: controller.signal }).then(
      (me) => setState({ status: 'ready', me }),
      (failure: unknown) => {
        if (failure instanceof UnauthorizedError || controller.signal.aborted) {
          return // already on the way to sign-in, or no longer needed
        }
        setState({
          status: 'error',
          message:
            failure instanceof ApiError && failure.status === 403
              ? 'Your account is not a member of a business.'
              : 'Could not load your business.',
        })
      },
    )
    return () => controller.abort()
  }, [api, attempt])

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900">
      <header className="border-b border-slate-200 bg-white">
        <div className="mx-auto flex max-w-5xl items-center justify-between px-4 py-3">
          <Link to="/" className="text-lg font-semibold">
            Dispatch AI
            {state.status === 'ready' && state.me.businessName && (
              <span className="ml-2 font-normal text-slate-500">· {state.me.businessName}</span>
            )}
          </Link>
          <nav className="ml-auto mr-4 text-sm">
            <Link to="/calendar" className="text-slate-600 underline">
              Calendar
            </Link>
          </nav>
          <button
            type="button"
            onClick={() => {
              signOut()
              void navigate('/sign-in', { replace: true })
            }}
            className="text-sm text-slate-600 underline"
          >
            Sign out
          </button>
        </div>
      </header>
      <main className="mx-auto max-w-5xl px-4 py-6">
        {state.status === 'loading' && (
          <p role="status" className="text-slate-600">
            Loading…
          </p>
        )}
        {state.status === 'error' && (
          <div role="alert" className="space-y-3">
            <p className="text-red-800">{state.message}</p>
            <button
              type="button"
              onClick={() => {
                setState({ status: 'loading' })
                setAttempt((n) => n + 1)
              }}
              className="rounded border border-slate-300 bg-white px-3 py-1"
            >
              Try again
            </button>
          </div>
        )}
        {state.status === 'ready' && !state.me.notificationsConfigured && (
          <p className="mb-4 rounded border border-amber-300 bg-amber-50 p-3 text-amber-950">
            No notification address is set: safety escalations and urgent requests are not emailed to you. Ask your
            administrator to add one to the business profile.
          </p>
        )}
        {state.status === 'ready' && (
          <BusinessContext.Provider value={state.me}>
            <Outlet />
          </BusinessContext.Provider>
        )}
      </main>
    </div>
  )
}
