import { useState, type FormEvent, type ReactNode } from 'react'
import { useLocation, useNavigate } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi, type SignInRedirectState } from '../api/context.ts'
import { useSession } from '../session/context.ts'

/**
 * Development sign-in: paste a token from `dotnet user-jwts`. It is checked against /api/me before it is saved.
 * Production sign-in (Cognito) arrives with the AWS pilot; until then a production build cannot sign in.
 */
export function SignInPage() {
  const api = useApi()
  const { signIn, ended } = useSession()
  const navigate = useNavigate()
  const state = (useLocation().state ?? {}) as SignInRedirectState

  const [token, setToken] = useState('')
  const [tenantId, setTenantId] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  if (!import.meta.env.DEV) {
    return (
      <SignInFrame>
        <p className="text-slate-700">Sign-in is not configured for this environment yet.</p>
      </SignInFrame>
    )
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    const session = { token: token.trim(), ...(tenantId.trim() ? { tenantId: tenantId.trim() } : {}) }
    if (!session.token) {
      setError('Paste a token first.')
      return
    }

    setBusy(true)
    setError(null)
    try {
      await api.getMe({ session, redirectOnUnauthorized: false })
      signIn(session)
      void navigate(state.from && state.from !== '/sign-in' ? state.from : '/', { replace: true })
    } catch (failure) {
      setError(
        failure instanceof UnauthorizedError
          ? 'That token was not accepted. Create a new one with dotnet user-jwts.'
          : failure instanceof ApiError && failure.status === 403
            ? 'This user is not a member of a business. If you belong to several, enter the business id.'
            : 'Could not reach the server. Is the API running?',
      )
    } finally {
      setBusy(false)
    }
  }

  return (
    <SignInFrame>
      {ended === 'expired' && (
        <p role="status" className="mb-4 rounded border border-amber-300 bg-amber-50 px-3 py-2 text-amber-900">
          Your session has ended. Please sign in again.
        </p>
      )}
      <form onSubmit={submit} className="space-y-4">
        <label className="block">
          <span className="block text-sm font-medium">Development token</span>
          <textarea
            value={token}
            onChange={(e) => setToken(e.target.value)}
            rows={4}
            className="mt-1 w-full rounded border border-slate-300 p-2 font-mono text-xs"
            placeholder="dotnet user-jwts create --name demo-owner --project src/DispatchAi.Api --output token"
          />
        </label>
        <label className="block">
          <span className="block text-sm font-medium">Business id (only if you belong to several)</span>
          <input
            value={tenantId}
            onChange={(e) => setTenantId(e.target.value)}
            className="mt-1 w-full rounded border border-slate-300 p-2"
          />
        </label>
        {error && (
          <p role="alert" className="text-red-700">
            {error}
          </p>
        )}
        <button type="submit" disabled={busy} className="rounded bg-slate-900 px-4 py-2 text-white disabled:opacity-50">
          {busy ? 'Signing in…' : 'Sign in'}
        </button>
      </form>
    </SignInFrame>
  )
}

function SignInFrame({ children }: { children: ReactNode }) {
  return (
    <main className="mx-auto mt-16 max-w-md rounded-lg border border-slate-200 bg-white p-6 shadow-sm">
      <h1 className="mb-4 text-xl font-semibold">Sign in to Dispatch AI</h1>
      {children}
    </main>
  )
}
