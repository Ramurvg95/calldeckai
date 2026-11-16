import { useCallback, useEffect, useId, useState } from 'react'
import { Link, Navigate, NavLink, Outlet, useNavigate } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import { useAuth } from '../auth/context.ts'
import { signOutUrl } from '../auth/hostedSignIn.ts'
import type { Me, SessionInfo } from '../api/types.ts'
import { BusinessContext, RefreshBusinessContext, ShellContext, useShell } from '../business/context.ts'
import { Button } from '../components/Button.tsx'
import { EmptyState } from '../components/EmptyState.tsx'
import { Icon, type IconName } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { useSession } from '../session/context.ts'

type ShellState = { status: 'loading' } | { status: 'ready'; info: SessionInfo; me: Me | null } | { status: 'error' }

type NavItem = { to: string; label: string; icon: IconName; end?: boolean; show: (info: SessionInfo, me: Me | null) => boolean }

const navigation: NavItem[] = [
  { to: '/', label: 'Overview', icon: 'home', end: true, show: (_, me) => me !== null },
  { to: '/calls', label: 'Calls', icon: 'phone', show: (_, me) => me !== null },
  { to: '/orders', label: 'Orders', icon: 'check', show: (_, me) => me?.businessType === 'restaurant' },
  { to: '/menu', label: 'Menu', icon: 'message', show: (_, me) => me?.businessType === 'restaurant' },
  { to: '/calendar', label: 'Calendar', icon: 'calendar', show: (_, me) => me !== null },
  { to: '/settings', label: 'Settings', icon: 'cog', show: (_, me) => me !== null },
  { to: '/team', label: 'Team', icon: 'user', show: (_, me) => me?.role === 'owner' },
  { to: '/admin', label: 'Admin', icon: 'filter', show: (info) => info.platformAdmin },
]

/**
 * The signed-in app shell (dashboard-redesign design V2): a sidebar on wide screens, a top bar with a menu on phones.
 * Loads the session first (tenant-onboarding design O6): which businesses the user belongs to and whether they are a
 * platform admin. Then it loads the chosen business: the only one, or the one picked in the switcher.
 */
export function Layout() {
  const api = useApi()
  const { session, signOut, selectBusiness } = useSession()
  const auth = useAuth()
  const navigate = useNavigate()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<ShellState>({ status: 'loading' })
  const [menuOpen, setMenuOpen] = useState(false)
  const menuId = useId()
  const chosenTenant = session?.tenantId

  useEffect(() => {
    const controller = new AbortController()
    const failed = (failure: unknown) => {
      if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
        setState({ status: 'error' })
      }
    }
    api.getSessionInfo({ signal: controller.signal }).then((info) => {
      const businesses = info.businesses
      if (businesses.length === 0) {
        setState({ status: 'ready', info, me: null })
        return
      }
      // With several businesses, the chosen one is sent as X-Tenant-Id; it must be one of theirs.
      if (businesses.length > 1 && !businesses.some((b) => b.tenantId === chosenTenant)) {
        selectBusiness(businesses[0]!.tenantId) // the session changes, and this runs again with it
        return
      }
      api.getMe({ signal: controller.signal }).then((me) => setState({ status: 'ready', info, me }), failed)
    }, failed)
    return () => controller.abort()
  }, [api, attempt, chosenTenant, selectBusiness])

  useEffect(() => {
    if (!menuOpen) {
      return
    }
    const onKey = (event: KeyboardEvent) => event.key === 'Escape' && setMenuOpen(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [menuOpen])

  // A reload keeps the page shown: the state only changes when the new answer arrives.
  const refreshBusiness = useCallback(() => setAttempt((n) => n + 1), [])
  const ready = state.status === 'ready' ? state : null

  function doSignOut() {
    signOut()
    if (auth.config) {
      auth.redirect(signOutUrl(auth.config)) // ends the hosted session too: the next visit asks for the password
      return
    }
    void navigate('/sign-in', { replace: true })
  }

  function switchTo(tenantId: string) {
    selectBusiness(tenantId)
    setMenuOpen(false)
    void navigate('/')
  }

  const account = ready && <Account info={ready.info} me={ready.me} onSwitch={switchTo} onSignOut={doSignOut} />

  return (
    <div className="min-h-screen bg-slate-50 font-sans text-slate-900">
      {/* Wide screens: the sidebar. */}
      <aside className="fixed inset-y-0 left-0 z-20 hidden w-60 flex-col border-r border-slate-200 bg-white lg:flex">
        <Brand />
        <nav aria-label="Main" className="flex-1 px-3 py-4">
          {ready && <NavItems info={ready.info} me={ready.me} />}
        </nav>
        {account}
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
            {ready && <NavItems info={ready.info} me={ready.me} onNavigate={() => setMenuOpen(false)} />}
          </nav>
          {account}
        </div>
      )}

      <div className="lg:pl-60">
        {ready?.me && !ready.me.notificationsConfigured && (
          <div className="border-b border-urgent-border bg-urgent-bg px-4 py-2.5 text-sm text-urgent-fg sm:px-8">
            <span className="inline-flex items-start gap-2">
              <Icon name="alert" className="mt-0.5 h-4 w-4" />
              No notification address is set: safety escalations and urgent requests are not emailed to you.{' '}
              {ready.me.role === 'owner' ? 'Add one in Settings, under Alerts.' : 'Ask an owner to add one in Settings.'}
            </span>
          </div>
        )}
        <main className="mx-auto max-w-6xl px-4 py-6 sm:px-8 sm:py-8">
          {state.status === 'loading' && <Skeleton label="Loading…" />}
          {state.status === 'error' && (
            <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
              <p className="text-safety-fg">Could not load your business.</p>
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
          {ready && (
            <ShellContext.Provider value={{ info: ready.info, me: ready.me }}>
              <RefreshBusinessContext.Provider value={refreshBusiness}>
                <Outlet />
              </RefreshBusinessContext.Provider>
            </ShellContext.Provider>
          )}
        </main>
      </div>
    </div>
  )
}

/**
 * The pages of one business. Without a membership: platform admins go to the admin area, anyone else is told how to
 * join (tenant-onboarding design O2).
 */
export function RequireBusiness() {
  const { info, me } = useShell()
  if (me) {
    return (
      <BusinessContext.Provider value={me}>
        <Outlet />
      </BusinessContext.Provider>
    )
  }
  if (info.platformAdmin) {
    return <Navigate to="/admin" replace />
  }
  return (
    <section>
      <h1 className="sr-only">Not a member yet</h1>
      <div className="rounded-xl border border-dashed border-slate-300 bg-white">
        <EmptyState title="You are not a member of a business yet.">Open the invitation link you were sent by email to join your business.</EmptyState>
      </div>
    </section>
  )
}

/** The admin area: platform admins only. The API refuses everyone else too; this only keeps the page honest. */
export function RequireAdmin() {
  const { info } = useShell()
  if (info.platformAdmin) {
    return <Outlet />
  }
  return (
    <div role="alert" className="rounded-xl border border-safety-border bg-safety-bg p-5 text-safety-fg">
      This page needs a platform admin.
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

function NavItems({ info, me, onNavigate }: { info: SessionInfo; me: Me | null; onNavigate?: () => void }) {
  return (
    <ul className="space-y-1">
      {navigation
        .filter((item) => item.show(info, me))
        .map((item) => (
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

function Account({ info, me, onSwitch, onSignOut }: { info: SessionInfo; me: Me | null; onSwitch: (tenantId: string) => void; onSignOut: () => void }) {
  const switchId = useId()
  return (
    <div className="border-t border-slate-200 px-3 py-4">
      {info.businesses.length > 1 && me ? (
        <div className="px-3 pb-2">
          <label htmlFor={switchId} className="block text-xs font-medium text-slate-500">
            Business
          </label>
          <select
            id={switchId}
            value={me.tenantId}
            onChange={(e) => onSwitch(e.target.value)}
            className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2 py-1.5 text-sm text-slate-900"
          >
            {info.businesses.map((b) => (
              <option key={b.tenantId} value={b.tenantId}>
                {b.name}
              </option>
            ))}
          </select>
        </div>
      ) : (
        me?.businessName && (
          <p className="truncate px-3 pb-2 text-sm font-medium text-slate-900" title={me.businessName}>
            {me.businessName}
          </p>
        )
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
