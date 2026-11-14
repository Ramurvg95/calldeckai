import { useState, type FormEvent, type ReactNode } from 'react'
import { useLocation, useNavigate } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi, type SignInRedirectState } from '../api/context.ts'
import { Button } from '../components/Button.tsx'
import { Icon, type IconName } from '../components/Icon.tsx'
import { useAuth } from '../auth/context.ts'
import { beginSignIn, type AuthConfig } from '../auth/hostedSignIn.ts'
import { useSession } from '../session/context.ts'

/**
 * Sign-in. Hosted (the AWS pilot, /config.json present): one button to Cognito's sign-in page (deploy-aws-pilot H6).
 * Development: paste a token from `dotnet user-jwts`, checked against the API before it is saved.
 */
export function SignInPage() {
  const { config } = useAuth()
  return config ? <HostedSignIn config={config} /> : <DevelopmentSignIn />
}

/** The pilot's sign-in: Cognito's own page, then back to where the person was (a join link included). */
function HostedSignIn({ config }: { config: AuthConfig }) {
  const { redirect } = useAuth()
  const { ended } = useSession()
  const state = (useLocation().state ?? {}) as SignInRedirectState
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function start() {
    setBusy(true)
    setError(null)
    try {
      redirect(await beginSignIn(config, state.from))
    } catch {
      setError('Sign-in could not be started. Check your connection and try again.')
      setBusy(false)
    }
  }

  return (
    <SignInFrame>
      {ended === 'expired' && (
        <p role="status" className="mb-5 rounded-lg border border-urgent-border bg-urgent-bg px-3 py-2 text-sm text-urgent-fg">
          Your session has ended. Please sign in again.
        </p>
      )}
      <p className="text-sm text-slate-600">You sign in on our secure sign-in page, then come straight back here.</p>
      {error && (
        <p role="alert" className="mt-4 rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-sm text-safety-fg">
          {error}
        </p>
      )}
      <Button variant="primary" className="mt-6 w-full" disabled={busy} onClick={() => void start()}>
        {busy ? 'Opening sign-in…' : 'Sign in'}
      </Button>
    </SignInFrame>
  )
}

function DevelopmentSignIn() {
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
        <p className="text-slate-600">Sign-in is not configured for this environment yet.</p>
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
      // The session answers people who have not joined a business yet, so an invited person can sign in to accept.
      await api.getSessionInfo({ session, redirectOnUnauthorized: false })
      signIn(session)
      void navigate(state.from && state.from !== '/sign-in' ? state.from : '/', { replace: true })
    } catch (failure) {
      setError(
        failure instanceof UnauthorizedError
          ? 'That token was not accepted. Create a new one with dotnet user-jwts.'
          : failure instanceof ApiError && failure.status === 403
            ? 'That token has no valid user. Create a new one with dotnet user-jwts.'
            : 'Could not reach the server. Is the API running?',
      )
    } finally {
      setBusy(false)
    }
  }

  return (
    <SignInFrame>
      {ended === 'expired' && (
        <p role="status" className="mb-5 rounded-lg border border-urgent-border bg-urgent-bg px-3 py-2 text-sm text-urgent-fg">
          Your session has ended. Please sign in again.
        </p>
      )}
      <form onSubmit={submit} className="space-y-5">
        <label className="block">
          <span className="block text-sm font-medium text-slate-700">Development token</span>
          <textarea
            value={token}
            onChange={(e) => setToken(e.target.value)}
            rows={4}
            className="mt-1.5 w-full rounded-lg border border-slate-300 p-3 font-mono text-xs shadow-sm focus:border-brand-600"
            placeholder="dotnet user-jwts create --name demo-owner --project src/DispatchAi.Api --output token"
          />
        </label>
        <label className="block">
          <span className="block text-sm font-medium text-slate-700">Business id (only if you belong to several)</span>
          <input
            value={tenantId}
            onChange={(e) => setTenantId(e.target.value)}
            className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 shadow-sm focus:border-brand-600"
          />
        </label>
        {error && (
          <p role="alert" className="rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-sm text-safety-fg">
            {error}
          </p>
        )}
        <Button type="submit" variant="primary" disabled={busy} className="w-full">
          {busy ? 'Signing in…' : 'Sign in'}
        </Button>
      </form>
    </SignInFrame>
  )
}

// For every kind of business on the platform: trades and restaurants (call-polish task 2.1).
const highlights: { icon: IconName; text: string }[] = [
  { icon: 'phone', text: 'Every call answered, day and night' },
  { icon: 'calendar', text: 'Bookings and orders taken for you' },
  { icon: 'alert', text: 'Urgent calls flagged at once' },
]

/** The sign-in look, shared with the join page. */
export function SignInFrame({
  children,
  title = 'Sign in to Dispatch AI',
  subtitle = 'See every call, booking and follow-up in one place.',
}: {
  children: ReactNode
  title?: string
  subtitle?: string
}) {
  return (
    <div className="flex min-h-screen bg-slate-50 font-sans text-slate-900">
      <aside className="hidden w-[44%] flex-col justify-between bg-gradient-to-br from-brand-700 to-brand-900 p-12 text-white lg:flex">
        <p className="flex items-center gap-2.5 text-lg font-semibold">
          <span className="flex h-9 w-9 items-center justify-center rounded-lg bg-white/15">
            <Icon name="phone" className="h-5 w-5" />
          </span>
          Dispatch AI
        </p>
        <div>
          <p className="text-3xl leading-tight font-semibold">Your AI receptionist, answering every call.</p>
          <ul className="mt-8 space-y-4">
            {highlights.map((h) => (
              <li key={h.text} className="flex items-center gap-3 text-brand-100">
                <span className="flex h-8 w-8 items-center justify-center rounded-full bg-white/10 text-white">
                  <Icon name={h.icon} className="h-4 w-4" />
                </span>
                {h.text}
              </li>
            ))}
          </ul>
        </div>
        <p className="text-sm text-brand-200">Built for local businesses</p>
      </aside>
      <main className="flex flex-1 items-center justify-center px-4 py-12">
        <div className="w-full max-w-md rounded-2xl border border-slate-200 bg-white p-8 shadow-sm">
          <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
          <p className="mt-1 mb-6 text-sm text-slate-600">{subtitle}</p>
          {children}
        </div>
      </main>
    </div>
  )
}
