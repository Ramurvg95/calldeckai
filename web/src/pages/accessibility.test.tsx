import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { call, demoBusiness, detail, memberHandlers, overview, overviewHandler, placedOrder, restaurantBusiness, pilotAuth } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

/** Heading levels in document order. */
function headingLevels(): number[] {
  return [...document.querySelectorAll('h1, h2, h3, h4, h5, h6')].map((h) => Number(h.tagName[1]))
}

function expectAccessible() {
  // Every button and link has an accessible name.
  for (const role of ['button', 'link'] as const) {
    const all = screen.queryAllByRole(role)
    expect(screen.queryAllByRole(role, { name: /\S/ })).toHaveLength(all.length)
  }

  // Headings start at level 1 and never skip a level going down.
  const levels = headingLevels()
  expect(levels[0]).toBe(1)
  levels.forEach((level, i) => {
    if (i > 0) {
      expect(level - levels[i - 1]!).toBeLessThanOrEqual(1)
    }
  })

  // Every form control has a label.
  for (const control of document.querySelectorAll('input, select, textarea')) {
    expect((control as HTMLInputElement).labels?.length || control.getAttribute('aria-label')).toBeTruthy()
  }
}

// dashboard-redesign task 5.2: headings, names and labels on every page (spec "Pages are accessible").
describe('accessibility', () => {
  it('sign-in', async () => {
    renderApp('/sign-in')
    await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })
    expectAccessible()
  })

  it('overview', async () => {
    server.use(
      ...memberHandlers(),
      overviewHandler(
        overview({
          week: { calls: 1, booked: 1, callbacks: 0, safety: 0, abandoned: 0, afterHours: 0, averageReplyMs: 2000 },
          recent: [call()],
          followUp: [{ id: 'conv-1', startedAtUtc: '2026-11-30T15:00:00Z', reason: 'callback_requested', callerName: 'Ram', callerNumber: '***6295', problem: null }],
        }),
      ),
    )
    renderApp('/', signedIn)
    await screen.findByRole('region', { name: 'Needs follow-up' })
    expectAccessible()
  })

  it('calls', async () => {
    server.use(...memberHandlers(), http.get('/api/conversations', () => HttpResponse.json({ items: [call({ outcome: 'safety_escalated', safetyFlags: ['life_safety'] })], nextCursor: 'c' })))
    renderApp('/calls?q=ram', signedIn)
    await screen.findByRole('table')
    expectAccessible()
  })

  it('call detail', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations/:id', () =>
        HttpResponse.json(detail({ notifications: [{ kind: 'urgent_booking', status: 'sent', sentAtUtc: '2026-11-30T15:02:00Z', recipients: 1, reason: null }] })),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)
    await screen.findByRole('region', { name: 'Transcript' })
    expectAccessible()
  })

  // phone-ordering task 5.1: the order card, with its highlighted allergy note.
  it('call detail with an order', async () => {
    server.use(
      ...memberHandlers(restaurantBusiness),
      http.get('/api/conversations/:id', () => HttpResponse.json(detail({ outcome: 'order_placed', summary: null, appointment: null, order: placedOrder() }))),
    )
    renderApp('/conversations/conv-1', signedIn)
    await screen.findByRole('region', { name: 'Order C-101' })
    expectAccessible()
  })

  // kitchen-orders task 3.1: the Orders page, with a card in each column and the done list.
  it('orders', async () => {
    const now = Date.now()
    const card = (id: string, number: string, status: string, textConsent = false) => ({
      id, number, status, version: 1, placedAtUtc: new Date(now - 300_000).toISOString(), pickupLocal: new Date(now + 900_000).toISOString(),
      acceptedAtUtc: null, readyAtUtc: null, pickedUpAtUtc: null, cancelledAtUtc: null, cancelReason: status === 'cancelled' ? 'other' : null,
      lines: [{ itemName: 'Mango lassi', quantity: 1, choices: [], note: 'peanut allergy', allergy: true, lineTotalCents: 450 }],
      subtotalCents: 450, taxCents: 37, totalCents: 487, customerName: 'Priya', customerPhone: '+12175550142', textConsent, conversationId: 'conv-1',
    })
    server.use(
      ...memberHandlers(restaurantBusiness),
      http.get('/api/orders', () =>
        HttpResponse.json({
          date: '2026-11-13', timeZone: 'America/Chicago', summary: { orders: 3, revenueCents: 1461 },
          orders: [card('o1', 'C-101', 'placed'), card('o2', 'C-102', 'accepted', true), card('o3', 'C-103', 'ready'), card('o4', 'C-104', 'cancelled')],
        }),
      ),
    )
    server.use(
      http.get('/api/callbacks', () =>
        HttpResponse.json([
          { id: 'cb-1', conversationId: 'conv-9', reason: 'order_not_finished', label: 'Order not finished', note: 'Not placed: 1 × Chicken Madras', orderNumber: null,
            customerName: 'Ravi', phone: '+13125550177', createdAtUtc: new Date(now - 120_000).toISOString(), status: 'open', version: 1, doneAtUtc: null },
          { id: 'cb-2', conversationId: 'conv-8', reason: 'change_order', label: 'Change to an order', note: 'add a naan', orderNumber: 'C-101',
            customerName: 'Priya', phone: '+12175550142', createdAtUtc: new Date(now - 600_000).toISOString(), status: 'done', version: 2, doneAtUtc: new Date(now).toISOString() },
        ]),
      ),
    )
    renderApp('/orders', signedIn)
    await screen.findByRole('article', { name: /C-101/ })
    await screen.findByRole('listitem', { name: 'Order not finished: Ravi' })
    expectAccessible()
  })

  it('calendar', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/calendar', () => HttpResponse.json({ connected: false, provider: null, calendarId: null, calendarName: null, status: null, connectedAtUtc: null })),
    )
    renderApp('/calendar', signedIn)
    await screen.findByRole('button', { name: 'Connect Google Calendar' })
    expectAccessible()
  })

  it('settings', async () => {
    const hours = [
      { day: 'monday', opens: '08:00', closes: '12:00' },
      { day: 'monday', opens: '13:00', closes: '17:00' },
    ]
    server.use(
      ...memberHandlers(),
      http.get('/api/settings', () =>
        HttpResponse.json({
          version: 1,
          updatedAtUtc: null,
          updatedBy: null,
          greetingAsSpoken: '',
          limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
          availableTrades: ['electrical', 'hvac', 'plumbing'],
          settings: {
            businessName: 'Main Street',
            timeZone: 'America/Chicago',
            hours,
            serviceAreaDescription: '',
            servicedPostalCodes: [],
            greeting: '',
            approvedGuidance: '',
            additionalInstructions: '',
            enabledTrades: ['plumbing'],
            notificationEmails: ['owner@example.com'],
            transferNumber: '+12175550199',
            transferHours: hours,
          },
        }),
      ),
    )
    renderApp('/settings', signedIn)
    await screen.findByRole('region', { name: 'Transfers' })
    expectAccessible()
  })

  // phone-ordering task 5.1: the "Phone orders" card.
  it('restaurant settings', async () => {
    server.use(
      ...memberHandlers(restaurantBusiness),
      http.get('/api/settings', () =>
        HttpResponse.json({
          version: 1,
          updatedAtUtc: null,
          updatedBy: null,
          greetingAsSpoken: '',
          limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
          availableTrades: [],
          settings: {
            businessName: 'Hyderabadi House',
            timeZone: 'America/Chicago',
            hours: [{ day: 'tuesday', opens: '11:00', closes: '22:00' }],
            serviceAreaDescription: '',
            servicedPostalCodes: [],
            greeting: '',
            approvedGuidance: '',
            additionalInstructions: '',
            enabledTrades: [],
            notificationEmails: ['kitchen@example.com'],
            transferNumber: null,
            transferHours: null,
            businessType: 'restaurant',
            ordering: { acceptingOrders: true, taxRateBasisPoints: 825, prepMinutes: 20, lastOrderMinutesBeforeClose: 15, maxItems: 30, maxTotalCents: 30000 },
          },
        }),
      ),
    )
    renderApp('/settings', signedIn)
    await screen.findByRole('region', { name: 'Phone orders' })
    expectAccessible()
  })

  // deploy-aws-pilot task 3.1: the hosted sign-in, and a return it cannot use.
  it('hosted sign-in', async () => {
    renderApp('/sign-in', undefined, { config: pilotAuth, redirect: () => {} })
    await screen.findByRole('button', { name: 'Sign in' })
    expectAccessible()
  })

  it('sign-in callback error', async () => {
    renderApp('/auth/callback?code=c&state=unknown', undefined, { config: pilotAuth, redirect: () => {} })
    await screen.findByRole('button', { name: 'Sign in again' })
    expectAccessible()
  })

  it('join', async () => {
    server.use(http.get('/api/invitations/preview', () => HttpResponse.json({ businessName: 'Rapid Plumbing', role: 'owner', expiresAtUtc: '2026-11-18T04:22:10Z' })))
    renderApp('/join?code=MSDpfG1_cdWZ7aQx9VbKc2mN4pRtYw3hJ8eLsUoA6fG', signedIn)
    await screen.findByRole('button', { name: 'Accept and join' })
    expectAccessible()
  })

  it('team', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/team', () =>
        HttpResponse.json({
          members: [
            { userId: 'demo-owner', email: 'owner@rapid.example', role: 'owner', joinedAtUtc: '2026-11-10T16:00:00Z', you: true },
            { userId: 'staff-1', email: null, role: 'staff', joinedAtUtc: null, you: false },
          ],
          invitations: [
            { inviteId: 'a'.repeat(32), email: 'tech@rapid.example', role: 'staff', status: 'pending', sentAtUtc: '2026-11-10T15:00:00Z', expiresAtUtc: '2026-11-17T15:00:00Z', emailSent: false, acceptedAtUtc: null },
          ],
        }),
      ),
    )
    renderApp('/team', signedIn)
    await screen.findByRole('region', { name: 'Members' })
    expectAccessible()
  })

  it('admin', async () => {
    server.use(
      http.get('/api/session', () => HttpResponse.json({ userId: 'platform-owner', platformAdmin: true, businesses: [] })),
      http.get('/api/admin/businesses', () =>
        HttpResponse.json([{ tenantId: 'rapid-plumbing', name: 'Rapid Plumbing', createdAtUtc: '2026-11-11T04:08:57Z', owners: 0, phoneNumber: null }]),
      ),
    )
    renderApp('/admin', signedIn)
    await screen.findByRole('table')
    expectAccessible()
  })

  it('admin business', async () => {
    server.use(
      http.get('/api/session', () => HttpResponse.json({ userId: 'platform-owner', platformAdmin: true, businesses: [] })),
      http.get('/api/admin/businesses', () =>
        HttpResponse.json([{ tenantId: 'rapid-plumbing', name: 'Rapid Plumbing', createdAtUtc: null, owners: 1, phoneNumber: '+12175550142' }]),
      ),
      http.get('/api/admin/businesses/:id/team', () => HttpResponse.json({ members: [], invitations: [] })),
    )
    renderApp('/admin/businesses/rapid-plumbing', signedIn)
    await userEvent.click(await screen.findByRole('tab', { name: 'Team and invitations' }))
    await screen.findByRole('region', { name: 'Invite someone' })
    expectAccessible()
    await userEvent.click(screen.getByRole('tab', { name: 'Phone number' }))
    expectAccessible()
  })

  it('menu', async () => {
    const restaurant = { ...demoBusiness, businessType: 'restaurant' as const }
    const menu = {
      categories: [
        {
          id: 'ct_aaaaaaaaaa',
          name: 'Pizzas',
          items: [
            {
              id: 'it_aaaaaaaaaa',
              name: 'Margherita',
              description: null,
              priceCents: 1200,
              tags: ['vegetarian'],
              available: true,
              availableHours: null,
              choiceGroups: [{ id: 'cg_aaaaaaaaaa', name: 'Size', min: 1, max: 1, options: [{ id: 'op_aaaaaaaaaa', name: 'Small', priceDeltaCents: 0 }] }],
            },
          ],
        },
      ],
    }
    server.use(
      ...memberHandlers(restaurant),
      http.get('/api/menu', () => HttpResponse.json({ version: 1, publishedAtUtc: '2026-11-11T18:00:00Z', publishedBy: 'self', menu, soldOutToday: [] })),
      http.get('/api/menu/draft', () =>
        HttpResponse.json({ version: 1, updatedAtUtc: null, updatedBy: null, menu, changes: { added: [], changed: [], removed: [], count: 0 }, published: true, liveVersion: 1 }),
      ),
    )
    renderApp('/menu', signedIn)
    await screen.findByRole('switch', { name: 'Margherita sold out today' })
    expectAccessible()
    await userEvent.click(screen.getByRole('tab', { name: 'Edit menu' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Edit Margherita' }))
    await userEvent.click(screen.getByRole('button', { name: 'Upload menu file' }))
    expectAccessible()
  })
})

