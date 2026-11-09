import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { call, meHandler } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

function listReturns(...items: ReturnType<typeof call>[]) {
  return http.get('/api/conversations', () => HttpResponse.json({ items, nextCursor: null }))
}

async function rows() {
  const table = await screen.findByRole('table')
  return within(table).getAllByRole('row').slice(1) // skip the header row
}

describe('conversation list', () => {
  // dashboard-web spec: "Conversations exist"
  it('shows one row per conversation, newest first, as returned', async () => {
    server.use(
      meHandler(),
      listReturns(
        call({ id: 'c3', startedAtUtc: '2026-11-30T17:30:00Z' }),
        call({ id: 'c2', startedAtUtc: '2026-11-30T16:00:00Z' }),
        call({ id: 'c1', startedAtUtc: '2026-11-30T15:00:00Z' }),
      ),
    )

    renderApp('/', signedIn)

    const shown = await rows()
    expect(shown).toHaveLength(3)
    expect(shown.map((row) => within(row).getByRole('link').textContent)).toEqual([
      'Nov 30, 2026, 11:30 AM',
      'Nov 30, 2026, 10:00 AM',
      'Nov 30, 2026, 9:00 AM',
    ])
  })

  it('shows every column, with times in the business time zone', async () => {
    server.use(meHandler(), listReturns(call({ trade: 'hvac', urgency: 'soon', outcome: 'lead_captured', durationSeconds: 184 })))

    renderApp('/', signedIn)

    const [row] = await rows()
    const cells = within(row!).getAllByRole('cell').map((cell) => cell.textContent)
    expect(cells).toEqual(['Nov 30, 2026, 9:00 AM', '***0123', '3m 04s', 'HVAC', 'Soon', 'Lead captured'])
  })

  it('uses a different business time zone when the business has one', async () => {
    server.use(meHandler({ userId: 'u', tenantId: 't', businessName: 'West', timeZone: 'America/Los_Angeles', notificationsConfigured: true }), listReturns(call()))

    renderApp('/', signedIn)

    const [row] = await rows()
    expect(within(row!).getByRole('link')).toHaveTextContent('Nov 30, 2026, 7:00 AM')
  })

  it('links each row to its detail page', async () => {
    server.use(meHandler(), listReturns(call({ id: 'conv-42' })))

    renderApp('/', signedIn)

    const [row] = await rows()
    expect(within(row!).getByRole('link')).toHaveAttribute('href', '/conversations/conv-42')
  })

  it('shows calls still in progress', async () => {
    server.use(meHandler(), listReturns(call({ outcome: null, durationSeconds: null, trade: null, urgency: null })))

    renderApp('/', signedIn)

    const [row] = await rows()
    expect(within(row!).getAllByRole('cell').slice(2).map((c) => c.textContent)).toEqual(['—', '—', '—', 'In progress'])
  })

  // dashboard-web spec: "Safety flag is highlighted"
  it('marks a safety-escalated call with a text label, not colour alone', async () => {
    server.use(
      meHandler(),
      listReturns(
        call({ id: 'safe', outcome: 'booked' }),
        call({ id: 'danger', outcome: 'safety_escalated', safetyFlags: ['life_safety'] }),
      ),
    )

    renderApp('/', signedIn)

    const [safe, danger] = await rows()
    expect(within(danger!).getByText('Safety escalation')).toBeVisible()
    expect(within(safe!).queryByText(/Safety/)).not.toBeInTheDocument()
  })

  it('marks a call flagged for safety review after it ended', async () => {
    server.use(meHandler(), listReturns(call({ outcome: 'info_only', safetyFlags: ['safety_review'] })))

    renderApp('/', signedIn)

    const [row] = await rows()
    expect(within(row!).getByText('Safety review')).toBeVisible()
    expect(within(row!).getByText('Info only')).toBeVisible()
  })

  it('keeps the warning icon out of what screen readers announce', async () => {
    server.use(meHandler(), listReturns(call({ outcome: 'safety_escalated', safetyFlags: ['life_safety'] })))

    renderApp('/', signedIn)

    const [row] = await rows()
    expect(within(row!).getByText('⚠')).toHaveAttribute('aria-hidden', 'true')
  })

  // dashboard-web spec: "No conversations"
  it('shows an empty-state message instead of a table', async () => {
    server.use(meHandler(), listReturns())

    renderApp('/', signedIn)

    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('shows a loading state until the calls arrive', async () => {
    let release!: () => void
    const gate = new Promise<void>((resolve) => (release = resolve))
    server.use(
      meHandler(),
      http.get('/api/conversations', async () => {
        await gate
        return HttpResponse.json({ items: [], nextCursor: null })
      }),
    )

    renderApp('/', signedIn)

    expect(await screen.findByText('Loading calls…')).toBeInTheDocument()
    release()
    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
    expect(screen.queryByText('Loading calls…')).not.toBeInTheDocument()
  })

  // dashboard-web spec: "API error"
  it('shows an error with a retry action that loads the calls', async () => {
    let failures = 1
    server.use(
      meHandler(),
      http.get('/api/conversations', () =>
        failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json({ items: [call()], nextCursor: null }),
      ),
    )

    renderApp('/', signedIn)

    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Your calls could not be loaded.')
    await userEvent.click(within(alert).getByRole('button', { name: 'Try again' }))

    expect(await rows()).toHaveLength(1)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('loads the next page with the cursor', async () => {
    server.use(
      meHandler(),
      http.get('/api/conversations', ({ request }) =>
        new URL(request.url).searchParams.get('cursor') === 'page-2'
          ? HttpResponse.json({ items: [call({ id: 'older' })], nextCursor: null })
          : HttpResponse.json({ items: [call({ id: 'newer' })], nextCursor: 'page-2' }),
      ),
    )

    renderApp('/', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Load more' }))

    await waitFor(async () => expect(await rows()).toHaveLength(2))
    expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument()
  })

  it('shows the business name in the header', async () => {
    server.use(meHandler(), listReturns())

    renderApp('/', signedIn)

    expect(await screen.findByText('· Main Street Home Services')).toBeInTheDocument()
  })

  it('offers a retry when the business cannot be loaded', async () => {
    let failures = 1
    server.use(
      http.get('/api/me', () =>
        failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json({ userId: 'u', tenantId: 't', businessName: null, timeZone: null }),
      ),
      listReturns(),
    )

    renderApp('/', signedIn)

    await userEvent.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Try again' }))

    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
  })
})
