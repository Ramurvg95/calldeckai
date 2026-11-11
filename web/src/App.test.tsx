import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'
import { loadSession } from './session/session.ts'
import { meHandler, overview, overviewHandler } from './test/fixtures.ts'
import { renderApp } from './test/renderApp.tsx'
import { server } from './test/server.ts'


describe('sign-in and sessions', () => {
  // dashboard-web spec: "Expired session"
  it('redirects to sign-in when the API responds with 401', async () => {
    server.use(meHandler(), http.get('/api/overview', () => new HttpResponse(null, { status: 401 })))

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
      http.get('/api/me', ({ request }) =>
        request.headers.get('Authorization') === 'Bearer good-token'
          ? HttpResponse.json({ userId: 'demo-owner', tenantId: 'demo-main-street', businessName: null, timeZone: null })
          : new HttpResponse(null, { status: 401 }),
      ),
      overviewHandler(),
    )
    const { router } = renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'good-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/')
    expect(loadSession()).toEqual({ token: 'good-token' })
  })

  it('returns to the page the user came from after signing in', async () => {
    server.use(
      http.get('/api/me', () => HttpResponse.json({ userId: 'u', tenantId: 't', businessName: null, timeZone: null })),
    )
    const { router } = renderApp('/conversations/abc')
    await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })

    await userEvent.type(screen.getByLabelText('Development token'), 'good-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    await waitFor(() => expect(router.state.location.pathname).toBe('/conversations/abc'))
  })

  it('keeps the user on sign-in with a message when the token is rejected', async () => {
    server.use(http.get('/api/me', () => new HttpResponse(null, { status: 401 })))
    const { router } = renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'bad-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('That token was not accepted')
    expect(router.state.location.pathname).toBe('/sign-in')
    expect(loadSession()).toBeNull()
  })

  it('explains a token whose user is not a member of a business', async () => {
    server.use(http.get('/api/me', () => HttpResponse.json({ title: 'Not a member' }, { status: 403 })))
    renderApp('/sign-in')

    await userEvent.type(screen.getByLabelText('Development token'), 'stranger')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('not a member of a business')
  })

  it('sends the chosen business id with every request', async () => {
    const seen: (string | null)[] = []
    server.use(
      http.get('/api/me', ({ request }) => {
        seen.push(request.headers.get('X-Tenant-Id'))
        return HttpResponse.json({ userId: 'u', tenantId: 'tenant-b', businessName: null, timeZone: null })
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

    // The heading renders before the page's request completes, so wait for the request itself.
    // Sign-in's check, the layout's /api/me, then the overview.
    await waitFor(() => expect(seen).toEqual(['tenant-b', 'tenant-b', 'tenant-b']))
  })

  it('signs out', async () => {
    server.use(meHandler(), overviewHandler())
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
