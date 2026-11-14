import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'
import { loadSession } from './session/session.ts'
import type { SessionInfo } from './api/types.ts'
import { demoBusiness, meHandler, memberHandlers, overview, overviewHandler } from './test/fixtures.ts'
import { renderApp } from './test/renderApp.tsx'
import { server } from './test/server.ts'

const session = (businesses: SessionInfo['businesses'], platformAdmin = false): SessionInfo => ({ userId: 'u', platformAdmin, businesses })

describe('sign-in and sessions', () => {
  // call-polish task 2.1: the side panel speaks to every kind of business, restaurants included.
  it('describes the product for any business, without a trade list', async () => {
    renderApp('/sign-in')

    expect(await screen.findByText('Your AI receptionist, answering every call.')).toBeInTheDocument()
    expect(screen.getByText('Bookings and orders taken for you')).toBeInTheDocument()
    expect(screen.queryByText(/plumbing|HVAC|electrical|trades/i)).not.toBeInTheDocument()
  })

  // dashboard-web spec: "Expired session"
  it('redirects to sign-in when the API responds with 401', async () => {
    server.use(...memberHandlers(), http.get('/api/overview', () => new HttpResponse(null, { status: 401 })))

    const { router } = renderApp('/', { token: 'expired-token' })

    expect(await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent('Your session has ended')
    expect(router.state.location.pathname).toBe('/sign-in')
    expect(loadSession()).toBeNull()
  })

  it('redirects to sign-in from a detail page too', async () => {
    server.use(http.get('/api/conversations/:id', () => new HttpResponse(null, { status: 401 })))

    // The detail page does not fetch yet (task 9.4); without a session it must still never render.
    const { router } = renderApp('/conversations/abc')

    expect(await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/sign-in')
  })

  it('shows no dashboard page and makes no request without a session', async () => {
    const requests = vi.fn()
    server.events.on('request:start', requests)

    renderApp('/')

    expect(await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Overview' })).not.toBeInTheDocument()
    expect(requests).not.toHaveBeenCalled()
    server.events.removeAllListeners()
  })

  it('signs in with a valid development token and opens the overview', async () => {
    server.use(
      http.get('/api/session', ({ request }) =>
        request.headers.get('Authorization') === 'Bearer good-token'
          ? HttpResponse.json(session([{ tenantId: 'demo-main-street', name: 'Main Street', role: 'owner', businessType: 'home_services' }]))
          : new HttpResponse(null, { status: 401 }),
      ),
      meHandler(),
      overviewHandler(),
    )
    const { router } = renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'good-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/')
    expect(loadSession()).toEqual({ token: 'good-token' })
  })

  it('returns to the page the user came from after signing in, with its query string', async () => {
    server.use(...memberHandlers(), http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null, scanLimitReached: false })))
    const { router } = renderApp('/calls?q=ram')
    await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })

    await userEvent.type(screen.getByLabelText('Development token'), 'good-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    await waitFor(() => expect(router.state.location.pathname + router.state.location.search).toBe('/calls?q=ram'))
  })

  it('keeps the user on sign-in with a message when the token is rejected', async () => {
    server.use(http.get('/api/session', () => new HttpResponse(null, { status: 401 })))
    const { router } = renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'bad-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('That token was not accepted')
    expect(router.state.location.pathname).toBe('/sign-in')
    expect(loadSession()).toBeNull()
  })

  // tenant-onboarding: a person who has not joined yet can sign in (to accept an invitation) and is told how to join.
  it('signs in a person who is not a member yet, and says how to join', async () => {
    server.use(http.get('/api/session', () => HttpResponse.json(session([]))))
    renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'stranger')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByText('You are not a member of a business yet.')).toBeInTheDocument()
    expect(screen.getByText(/Open the invitation link you were sent/)).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Overview' })).not.toBeInTheDocument()
  })

  it('sends the chosen business id with every request', async () => {
    const seen: (string | null)[] = []
    server.use(
      http.get('/api/session', () =>
        HttpResponse.json(session([{ tenantId: 'tenant-a', name: 'A Plumbing', role: 'owner', businessType: 'home_services' }, { tenantId: 'tenant-b', name: 'B Heating', role: 'staff', businessType: 'home_services' }])),
      ),
      http.get('/api/me', ({ request }) => {
        seen.push(request.headers.get('X-Tenant-Id'))
        return HttpResponse.json({ ...demoBusiness, tenantId: request.headers.get('X-Tenant-Id'), role: 'owner' })
      }),
      http.get('/api/overview', ({ request }) => {
        seen.push(request.headers.get('X-Tenant-Id'))
        return HttpResponse.json(overview())
      }),
    )
    renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'good-token')
    await userEvent.type(screen.getByLabelText(/Business id/), 'tenant-b')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    await screen.findByRole('heading', { name: 'Overview' })

    // The layout's /api/me, then the overview.
    await waitFor(() => expect(seen).toEqual(['tenant-b', 'tenant-b']))
  })

  it('signs out', async () => {
    server.use(...memberHandlers(), overviewHandler())
    const { router } = renderApp('/', { token: 'good-token' })

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }))

    expect(router.state.location.pathname).toBe('/sign-in')
    expect(loadSession()).toBeNull()
  })

  it('offers no token sign-in in a production build', async () => {
    vi.stubEnv('DEV', false)
    try {
      renderApp('/sign-in')

      expect(await screen.findByText('Sign-in is not configured for this environment yet.')).toBeInTheDocument()
      expect(screen.queryByLabelText('Development token')).not.toBeInTheDocument()
    } finally {
      vi.unstubAllEnvs()
    }
  })
})
