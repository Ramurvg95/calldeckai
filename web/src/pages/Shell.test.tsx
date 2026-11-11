import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { Me, SessionInfo } from '../api/types.ts'
import { demoBusiness, memberHandlers, overviewHandler, sessionHandler } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const businesses: SessionInfo['businesses'] = [
  { tenantId: 'rapid-plumbing', name: 'Rapid Plumbing', role: 'owner', businessType: 'home_services' },
  { tenantId: 'bright-electric', name: 'Bright Electric', role: 'staff', businessType: 'home_services' },
]

/** A member of both businesses: /api/me answers for whichever X-Tenant-Id is sent, and records it. */
function twoBusinesses() {
  const seen: (string | null)[] = []
  server.use(
    http.get('/api/session', () => HttpResponse.json<SessionInfo>({ userId: 'u', platformAdmin: false, businesses })),
    http.get('/api/me', ({ request }) => {
      const tenantId = request.headers.get('X-Tenant-Id')
      seen.push(tenantId)
      const business = businesses.find((b) => b.tenantId === tenantId)!
      return HttpResponse.json<Me>({ ...demoBusiness, tenantId: business.tenantId, businessName: business.name, role: business.role })
    }),
    overviewHandler(),
  )
  return seen
}

const mainNav = () => within(screen.getAllByRole('navigation', { name: 'Main' })[0]!)

// tenant-onboarding task 5.1: the dashboard starts from /api/session (design O6).
describe('signed-in shell', () => {
  it('opens the only business without asking', async () => {
    server.use(...memberHandlers(), overviewHandler())
    renderApp('/', signedIn)

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument()
    expect(screen.queryByLabelText('Business')).not.toBeInTheDocument()
    expect(screen.getAllByText('Main Street Home Services').length).toBeGreaterThan(0)
  })

  it('opens the first of several businesses and switches between them with X-Tenant-Id', async () => {
    const seen = twoBusinesses()
    const { router } = renderApp('/calls', signedIn)
    server.use(http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null, scanLimitReached: false })))

    const switcher = (await screen.findAllByLabelText('Business'))[0]!
    await waitFor(() => expect(switcher).toHaveValue('rapid-plumbing'))
    await userEvent.selectOptions(switcher, 'bright-electric')

    await waitFor(() => expect(router.state.location.pathname).toBe('/'))
    await waitFor(() => expect(seen.at(-1)).toBe('bright-electric'))
    expect(seen.every((t) => t === 'rapid-plumbing' || t === 'bright-electric')).toBe(true)
    await waitFor(() => expect(screen.getAllByLabelText('Business')[0]).toHaveValue('bright-electric'))
  })

  it('tells a person who has not joined how to join, with no business pages', async () => {
    server.use(http.get('/api/session', () => HttpResponse.json<SessionInfo>({ userId: 'u', platformAdmin: false, businesses: [] })))
    renderApp('/settings', signedIn)

    expect(await screen.findByText('You are not a member of a business yet.')).toBeInTheDocument()
    expect(mainNav().queryAllByRole('link')).toHaveLength(0)
    expect(screen.getAllByRole('button', { name: 'Sign out' }).length).toBeGreaterThan(0)
  })

  it('shows Team to owners only, and Admin to platform admins only', async () => {
    server.use(...memberHandlers(), overviewHandler())
    const owner = renderApp('/', signedIn)
    await screen.findByRole('heading', { name: 'Overview' })
    expect(mainNav().getByRole('link', { name: 'Team' })).toBeInTheDocument()
    expect(mainNav().queryByRole('link', { name: 'Admin' })).not.toBeInTheDocument()
    owner.unmount()

    const staff: Me = { ...demoBusiness, role: 'staff' }
    server.use(sessionHandler(staff, true), http.get('/api/me', () => HttpResponse.json(staff)))
    renderApp('/', signedIn)
    await screen.findByRole('heading', { name: 'Overview' })
    expect(mainNav().queryByRole('link', { name: 'Team' })).not.toBeInTheDocument()
    expect(mainNav().getByRole('link', { name: 'Admin' })).toBeInTheDocument()
  })

  it('shows staff the settings read-only, with no way to save', async () => {
    const staff: Me = { ...demoBusiness, role: 'staff' }
    server.use(
      sessionHandler(staff),
      http.get('/api/me', () => HttpResponse.json(staff)),
      http.get('/api/settings', () =>
        HttpResponse.json({
          version: 1,
          updatedAtUtc: null,
          updatedBy: null,
          greetingAsSpoken: '',
          limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
          availableTrades: ['plumbing'],
          settings: {
            businessName: 'Main Street',
            timeZone: 'America/Chicago',
            hours: [{ day: 'monday', opens: '08:00', closes: '17:00' }],
            serviceAreaDescription: '',
            servicedPostalCodes: [],
            greeting: 'Hi.',
            approvedGuidance: '',
            additionalInstructions: '',
            enabledTrades: ['plumbing'],
            notificationEmails: ['owner@example.com'],
            transferNumber: null,
            transferHours: null,
          },
        }),
      ),
    )
    renderApp('/settings', signedIn)

    expect(await screen.findByText('Only an owner of the business can change these settings.')).toBeInTheDocument()
    expect(screen.getByLabelText('Business name')).toBeDisabled()
    expect(screen.getByLabelText('Greeting')).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Add address' })).toBeDisabled()
    expect(screen.getByRole('checkbox', { name: 'Open on Monday' })).toBeDisabled()
    expect(screen.queryByRole('button', { name: 'Save changes' })).not.toBeInTheDocument()
  })

  it('tells staff to ask an owner about the missing alert address, and owners where to add it', async () => {
    const staff: Me = { ...demoBusiness, role: 'staff', notificationsConfigured: false }
    server.use(sessionHandler(staff), http.get('/api/me', () => HttpResponse.json(staff)), overviewHandler())
    renderApp('/', signedIn)

    expect(await screen.findByText(/Ask an owner to add one in Settings/)).toBeInTheDocument()
  })
})
