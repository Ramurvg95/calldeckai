import { useCallback, useEffect, useId, useState } from 'react'
import { Link, NavLink, Outlet, useNavigate } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { Me } from '../api/types.ts'
import { BusinessContext, RefreshBusinessContext } from '../business/context.ts'
import { Button } from '../components/Button.tsx'
import { Icon, type IconName } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { useSession } from '../session/context.ts'

type MeState = { status: 'loading' } | { status: 'ready'; me: Me } | { status: 'error'; message: string }

const navigation: { to: string; label: string; icon: IconName; end?: boolean }[] = [
  { to: '/', label: 'Overview', icon: 'home', end: true },
  { to: '/calls', label: 'Calls', icon: 'phone' },
  { to: '/calendar', label: 'Calendar', icon: 'calendar' },
  { to: '/settings', label: 'Settings', icon: 'cog' },
]

/**
 * The signed-in app shell (dashboard-redesign design V2): a sidebar on wide screens, a top bar with a menu on phones.
 * Loads the business once (name, time zone, alert setup), then shows the page.
 */
export function Layout() {
  const api = useApi()
  const { signOut } = useSession()
  const navigate = useNavigate()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<MeState>({ status: 'loading' })
  const [menuOpen, setMenuOpen] = useState(false)
  const menuId = useId()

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

  useEffect(() => {
    if (!menuOpen) {
      return
    }
    const onKey = (event: KeyboardEvent) => event.key === 'Escape' && setMenuOpen(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [menuOpen])

  const businessName = state.status === 'ready' ? state.me.businessName : null
  // A reload keeps the page shown: the state only changes when the new answer arrives.
  const refreshBusiness = useCallback(() => setAttempt((n) => n + 1), [])

  function doSignOut() {
    signOut()
    void navigate('/sign-in', { replace: true })
  }

  return (
    <div className="min-h-screen bg-slate-50 font-sans text-slate-900">
      {/* Wide screens: the sidebar. */}
      <aside className="fixed inset-y-0 left-0 z-20 hidden w-60 flex-col border-r border-slate-200 bg-white lg:flex">
        <Brand />
        <nav aria-label="Main" className="flex-1 px-3 py-4">
          <NavItems />
        </nav>
        <Account businessName={businessName} onSignOut={doSignOut} />
      </aside>

      {/* Phones and narrow windows: the top bar and its menu. */}
      <header className="sticky top-0 z-20 flex items-center justify-between border-b border-slate-200 bg-white px-4 py-3 lg:hidden">
        <Brand compact />
        <button
          type="button"
          aria-expanded={menuOpen}
          aria-controls={menuId}
          onClick={() => setMenuOpen((open) => !open)}
          className="rounded-lg p-2 text-slate-600 hover:bg-slate-100"
        >
          <Icon name={menuOpen ? 'close' : 'menu'} className="h-6 w-6" />
          <span className="sr-only">{menuOpen ? 'Close menu' : 'Open menu'}</span>
        </button>
      </header>
      {menuOpen && (
        <div id={menuId} className="border-b border-slate-200 bg-white px-3 pb-3 shadow-sm lg:hidden">
          <nav aria-label="Menu" className="pt-2">
            {/* Choosing a page closes the menu. */}
            <NavItems onNavigate={() => setMenuOpen(false)} />
          </nav>
          <Account businessName={businessName} onSignOut={doSignOut} />
        </div>
      )}

      <div className="lg:pl-60">
        {state.status === 'ready' && !state.me.notificationsConfigured && (
          <div className="border-b border-urgent-border bg-urgent-bg px-4 py-2.5 text-sm text-urgent-fg sm:px-8">
            <span className="inline-flex items-start gap-2">
              <Icon name="alert" className="mt-0.5 h-4 w-4" />
              No notification address is set: safety escalations and urgent requests are not emailed to you. Ask your
              administrator to add one to the business profile.
            </span>
          </div>
        )}
        <main className="mx-auto max-w-6xl px-4 py-6 sm:px-8 sm:py-8">
          {state.status === 'loading' && <Skeleton label="Loading…" />}
          {state.status === 'error' && (
            <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
              <p className="text-safety-fg">{state.message}</p>
              <Button
                onClick={() => {
                  setState({ status: 'loading' })
                  setAttempt((n) => n + 1)
                }}
              >
                Try again
              </Button>
            </div>
          )}
          {state.status === 'ready' && (
            <BusinessContext.Provider value={state.me}>
              <RefreshBusinessContext.Provider value={refreshBusiness}>
                <Outlet />
              </RefreshBusinessContext.Provider>
            </BusinessContext.Provider>
          )}
        </main>
      </div>
    </div>
  )
}

function Brand({ compact = false }: { compact?: boolean }) {
  return (
    <Link to="/" className={`flex items-center gap-2.5 font-semibold text-slate-900 ${compact ? '' : 'px-5 py-5'}`}>
      <span className="flex h-8 w-8 items-center justify-center rounded-lg bg-brand-600 text-white">
        <Icon name="phone" className="h-4 w-4" />
      </span>
      Dispatch AI
    </Link>
  )
}

function NavItems({ onNavigate }: { onNavigate?: () => void }) {
  return (
    <ul className="space-y-1">
      {navigation.map((item) => (
        <li key={item.to}>
          <NavLink
            to={item.to}
            end={item.end}
            onClick={onNavigate}
            className={({ isActive }) =>
              `flex items-center gap-3 rounded-lg px-3 py-2 text-sm font-medium transition-colors ${
                isActive ? 'bg-brand-50 text-brand-700' : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
              }`
            }
          >
            <Icon name={item.icon} />
            {item.label}
          </NavLink>
        </li>
      ))}
    </ul>
  )
}

function Account({ businessName, onSignOut }: { businessName: string | null; onSignOut: () => void }) {
  return (
    <div className="border-t border-slate-200 px-3 py-4">
      {businessName && (
        <p className="truncate px-3 pb-2 text-sm font-medium text-slate-900" title={businessName}>
          {businessName}
        </p>
      )}
      <button
        type="button"
        onClick={onSignOut}
        className="flex w-full items-center gap-3 rounded-lg px-3 py-2 text-sm font-medium text-slate-600 hover:bg-slate-100 hover:text-slate-900"
      >
        <Icon name="logout" />
        Sign out
      </button>
    </div>
  )
}
