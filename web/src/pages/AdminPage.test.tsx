import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { AdminBusiness, SessionInfo, SettingsView, Team } from '../api/types.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'admin-token' }

const rapid: AdminBusiness = { tenantId: 'rapid-plumbing', name: 'Rapid Plumbing', createdAtUtc: '2026-11-11T04:08:57Z', owners: 0, phoneNumber: null, type: 'home_services' }
const demo: AdminBusiness = { tenantId: 'demo-main-street', name: 'Main Street Home Services', createdAtUtc: null, owners: 1, phoneNumber: '+14016846065', type: 'home_services' }

const settingsView: SettingsView = {
  version: 1,
  updatedAtUtc: null,
  updatedBy: null,
  greetingAsSpoken: '',
  limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
  availableTrades: ['electrical', 'hvac', 'plumbing'],
  settings: {
    businessName: 'Rapid Plumbing',
    timeZone: 'America/Chicago',
    hours: [{ day: 'monday', opens: '08:00', closes: '17:00' }],
    serviceAreaDescription: '',
    servicedPostalCodes: [],
    greeting: 'Thanks for calling Rapid Plumbing. How can I help?',
    approvedGuidance: '',
    additionalInstructions: '',
    enabledTrades: ['plumbing'],
    notificationEmails: [],
    transferNumber: null,
    transferHours: null,
  },
}

/** A platform admin who is a member of no business, and the admin API. Records each change. */
function adminApi() {
  const calls: string[] = []
  let businesses = [demo, rapid]
  server.use(
    http.get('/api/session', () => HttpResponse.json<SessionInfo>({ userId: 'platform-owner', platformAdmin: true, businesses: [] })),
    http.get('/api/admin/businesses', () => HttpResponse.json(businesses)),
    http.post('/api/admin/businesses', async ({ request }) => {
      const body = (await request.json()) as { id: string; name: string; timeZone: string; type?: AdminBusiness['type']; trades: string[] }
      calls.push(`create ${body.id} ${body.name} ${body.timeZone} ${body.trades.join('+')}`)
      if (body.id === 'taken') {
        return HttpResponse.json({ title: "A business with the id 'taken' already exists." }, { status: 409 })
      }
      if (body.id.includes(' ')) {
        return HttpResponse.json({ title: 'Some values are not valid.', errors: { id: ['Use 3–40 lowercase letters, digits and hyphens, for example rapid-plumbing.'] } }, { status: 400 })
      }
      const created: AdminBusiness = { tenantId: body.id, name: body.name, createdAtUtc: '2026-11-11T05:00:00Z', owners: 0, phoneNumber: null, type: body.type ?? 'home_services' }
      businesses = [...businesses, created]
      return HttpResponse.json(created, { status: 201 })
    }),
    http.get('/api/admin/businesses/:id/settings', () => HttpResponse.json(settingsView)),
    http.put('/api/admin/businesses/:id/settings', async ({ request, params }) => {
      const body = (await request.json()) as { version: number; settings: SettingsView['settings'] }
      calls.push(`settings ${String(params.id)} ${body.settings.greeting}`)
      return HttpResponse.json({ ...settingsView, version: 2, updatedBy: 'self', updatedAtUtc: '2026-11-11T05:00:00Z', settings: body.settings })
    }),
    http.put('/api/admin/businesses/:id/phone-number', async ({ request, params }) => {
      const body = (await request.json()) as { e164: string; providerNumberId: string }
      calls.push(`phone ${String(params.id)} ${body.e164} ${body.providerNumberId}`)
      return HttpResponse.json({ ...rapid, phoneNumber: body.e164 })
    }),
    http.get('/api/admin/businesses/:id/team', () => HttpResponse.json<Team>({ members: [], invitations: [] })),
    http.post('/api/admin/businesses/:id/invitations', async ({ request, params }) => {
      const body = (await request.json()) as { email: string; role: string }
      calls.push(`invite ${String(params.id)} ${body.email} ${body.role}`)
      return HttpResponse.json(
        {
          invitation: { inviteId: 'c'.repeat(32), email: body.email, role: body.role, status: 'pending', sentAtUtc: '2026-11-11T05:00:00Z', expiresAtUtc: '2026-11-18T05:00:00Z', emailSent: true, acceptedAtUtc: null },
          link: 'http://localhost:5173/join?code=admin-made-code',
        },
        { status: 201 },
      )
    }),
  )
  return calls
}

// tenant-onboarding task 5.4: the admin area (design O6).
describe('admin area', () => {
  it('takes a platform admin with no business to the admin area', async () => {
    adminApi()
    const { router } = renderApp('/', signedIn)

    expect(await screen.findByRole('heading', { level: 1, name: 'Admin' })).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/admin')
  })

  it('lists businesses with whether the owner joined and their number', async () => {
    adminApi()
    renderApp('/admin', signedIn)

    const table = await screen.findByRole('table')
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows.map((r) => within(r).getAllByRole('cell').map((c) => c.textContent))).toEqual([
      ['Main Street Home Servicesdemo-main-street', 'Home services', 'Joined', '+14016846065', '—'],
      ['Rapid Plumbingrapid-plumbing', 'Home services', 'Not joined yet', 'None', 'Nov 11, 2026, 4:08 AM'],
    ])
  })

  it('creates a business and opens it', async () => {
    const calls = adminApi()
    const { router } = renderApp('/admin', signedIn)

    await userEvent.type(await screen.findByLabelText('Business name'), 'Bright Electric')
    await userEvent.type(screen.getByLabelText('Business id'), 'bright-electric')
    await userEvent.selectOptions(screen.getByLabelText('Time zone'), 'America/Denver')
    await userEvent.click(screen.getByRole('checkbox', { name: 'Electrical' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Plumbing' }))
    await userEvent.click(screen.getByRole('button', { name: 'Create business' }))

    await waitFor(() => expect(router.state.location.pathname).toBe('/admin/businesses/bright-electric'))
    expect(calls).toEqual(['create bright-electric Bright Electric America/Denver electrical'])
    expect(await screen.findByRole('heading', { level: 1, name: 'Bright Electric' })).toBeInTheDocument()
  })

  it('shows field errors and a taken id', async () => {
    adminApi()
    renderApp('/admin', signedIn)

    await userEvent.type(await screen.findByLabelText('Business name'), 'X')
    await userEvent.type(screen.getByLabelText('Business id'), 'Not Valid')
    await userEvent.click(screen.getByRole('button', { name: 'Create business' }))
    expect(await screen.findByText(/Use 3–40 lowercase letters/)).toBeInTheDocument()
    expect(screen.getByLabelText('Business id')).toBeInvalid()

    await userEvent.clear(screen.getByLabelText('Business id'))
    await userEvent.type(screen.getByLabelText('Business id'), 'taken')
    await userEvent.click(screen.getByRole('button', { name: 'Create business' }))
    expect(await screen.findByRole('alert')).toHaveTextContent("A business with the id 'taken' already exists.")
  })

  it("edits a business's settings with the Settings editor", async () => {
    const calls = adminApi()
    renderApp('/admin/businesses/rapid-plumbing', signedIn)

    const greeting = await screen.findByLabelText('Greeting')
    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'Set up by Dispatch AI.')
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }))

    expect(await screen.findByText('Settings saved. Changes apply from the next call.')).toBeInTheDocument()
    expect(calls).toEqual(['settings rapid-plumbing Set up by Dispatch AI.'])
  })

  it('assigns the phone number', async () => {
    const calls = adminApi()
    renderApp('/admin/businesses/rapid-plumbing', signedIn)

    await userEvent.click(await screen.findByRole('tab', { name: 'Phone number' }))
    expect(screen.getByRole('tab', { name: 'Phone number' })).toHaveAttribute('aria-selected', 'true')
    await userEvent.type(screen.getByLabelText('Number callers dial'), '+12175550142')
    await userEvent.type(screen.getByLabelText('Vapi phone number id'), 'abc-123')
    await userEvent.click(screen.getByRole('button', { name: 'Assign number' }))

    expect(await screen.findByRole('status')).toHaveTextContent('Calls to +12175550142 now reach Rapid Plumbing.')
    expect(calls).toEqual(['phone rapid-plumbing +12175550142 abc-123'])
  })

  it('invites the owner, as owner by default, and shows the link once', async () => {
    const calls = adminApi()
    renderApp('/admin/businesses/rapid-plumbing', signedIn)

    await userEvent.click(await screen.findByRole('tab', { name: 'Team and invitations' }))
    await userEvent.type(await screen.findByLabelText('Email address'), 'owner@rapid.example')
    await userEvent.click(screen.getByRole('button', { name: 'Send invitation' }))

    expect(await screen.findByText('Invitation emailed to owner@rapid.example.')).toBeInTheDocument()
    expect(screen.getByLabelText(/Join link/)).toHaveValue('http://localhost:5173/join?code=admin-made-code')
    expect(calls).toEqual(['invite rapid-plumbing owner@rapid.example owner'])
  })

  it('says when a business does not exist', async () => {
    adminApi()
    renderApp('/admin/businesses/no-such-business', signedIn)

    expect(await screen.findByRole('heading', { name: 'Business not found' })).toBeInTheDocument()
  })

  it('keeps the admin area from anyone who is not a platform admin', async () => {
    server.use(http.get('/api/session', () => HttpResponse.json<SessionInfo>({ userId: 'u', platformAdmin: false, businesses: [] })))
    renderApp('/admin', signedIn)

    expect(await screen.findByRole('alert')).toHaveTextContent('This page needs a platform admin.')
  })

  // business-types task 3.2: creating a restaurant.
  it('creates a restaurant, which has no services to choose', async () => {
    const calls = adminApi()
    renderApp('/admin', signedIn)

    await userEvent.type(await screen.findByLabelText('Business name'), "Luigi's Pizza")
    await userEvent.type(screen.getByLabelText('Business id'), 'luigis-pizza')
    expect(screen.getByRole('group', { name: 'Services' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: 'Restaurant (phone orders)' }))
    expect(screen.queryByRole('group', { name: 'Services' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Create business' }))

    await waitFor(() => expect(calls).toEqual(["create luigis-pizza Luigi's Pizza America/Chicago "]))
  })

  // restaurant-menu task 3.2: the admin area's Menu tab, for restaurants only.
  it('shows a Menu tab for restaurants only', async () => {
    adminApi()
    server.use(
      http.get('/api/admin/businesses', () => HttpResponse.json([demo, { ...rapid, tenantId: 'luigis-pizza', name: "Luigi's Pizza", type: 'restaurant' }])),
      http.get('/api/admin/businesses/:id/menu', () => HttpResponse.json({ version: null, publishedAtUtc: null, publishedBy: null, menu: { categories: [] }, soldOutToday: [] })),
    )
    const restaurantPage = renderApp('/admin/businesses/luigis-pizza', signedIn)
    await userEvent.click(await screen.findByRole('tab', { name: 'Menu' }))
    expect(await screen.findByText(/Not published yet/)).toBeInTheDocument()
    restaurantPage.unmount()

    renderApp('/admin/businesses/demo-main-street', signedIn)
    await screen.findByRole('tab', { name: 'Settings' })
    expect(screen.queryByRole('tab', { name: 'Menu' })).not.toBeInTheDocument()
  })
})

