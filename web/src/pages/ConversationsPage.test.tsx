import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { call, demoBusiness, memberHandlers, sessionHandler } from '../test/fixtures.ts'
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
      ...memberHandlers(),
      listReturns(
        call({ id: 'c3', startedAtUtc: '2026-11-30T17:30:00Z' }),
        call({ id: 'c2', startedAtUtc: '2026-11-30T16:00:00Z' }),
        call({ id: 'c1', startedAtUtc: '2026-11-30T15:00:00Z' }),
      ),
    )

    renderApp('/calls', signedIn)

    const shown = await rows()
    expect(shown).toHaveLength(3)
    expect(shown.map((row) => within(row).getByRole('link').textContent)).toEqual([
      'Nov 30, 2026, 11:30 AM',
      'Nov 30, 2026, 10:00 AM',
      'Nov 30, 2026, 9:00 AM',
    ])
  })

  it('shows every column, with times in the business time zone', async () => {
    server.use(
      ...memberHandlers(),
      listReturns(call({ trade: 'hvac', urgency: 'soon', outcome: 'lead_captured', durationSeconds: 184, callerName: 'Ram Patel', problem: 'Not heating' })),
    )

    renderApp('/calls', signedIn)

    // dashboard-redesign task 2.3: When, Caller (name and masked number), Problem (and trade), Urgency, Outcome, Duration.
    const [row] = await rows()
    const cells = within(row!).getAllByRole('cell').map((cell) => cell.textContent)
    expect(cells).toEqual(['Nov 30, 2026, 9:00 AM', 'Ram Patel***0123', 'Not heatingHVAC', 'Soon', 'Callback requested', '3m 04s'])
  })

  it('uses a different business time zone when the business has one', async () => {
    server.use(...memberHandlers({ userId: 'u', tenantId: 't', businessName: 'West', timeZone: 'America/Los_Angeles', notificationsConfigured: true, role: 'owner', businessType: 'home_services' }), listReturns(call()))

    renderApp('/calls', signedIn)

    const [row] = await rows()
    expect(within(row!).getByRole('link')).toHaveTextContent('Nov 30, 2026, 7:00 AM')
  })

  it('links each row to its detail page', async () => {
    server.use(...memberHandlers(), listReturns(call({ id: 'conv-42' })))

    renderApp('/calls', signedIn)

    const [row] = await rows()
    expect(within(row!).getByRole('link')).toHaveAttribute('href', '/conversations/conv-42')
  })

  it('shows calls still in progress', async () => {
    server.use(...memberHandlers(), listReturns(call({ outcome: null, durationSeconds: null, trade: null, urgency: null })))

    renderApp('/calls', signedIn)

    const [row] = await rows()
    expect(within(row!).getAllByRole('cell').slice(2).map((c) => c.textContent)).toEqual(['——', '—', 'In progress', '—'])
  })

  // dashboard-web spec: "Safety flag is highlighted"
  it('marks a safety-escalated call with a text label, not colour alone', async () => {
    server.use(
      ...memberHandlers(),
      listReturns(
        call({ id: 'safe', outcome: 'booked' }),
        call({ id: 'danger', outcome: 'safety_escalated', safetyFlags: ['life_safety'] }),
      ),
    )

    renderApp('/calls', signedIn)

    const [safe, danger] = await rows()
    expect(within(danger!).getByText('Safety escalation')).toBeVisible()
    expect(within(safe!).queryByText(/Safety/)).not.toBeInTheDocument()
  })

  // phone-ordering task 5.1: an order call's outcome, and the filter for it.
  it('shows "Order placed" and filters by it', async () => {
    const asked: string[] = []
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations', ({ request }) => {
        asked.push(new URL(request.url).search)
        return HttpResponse.json({ items: [call({ outcome: 'order_placed', trade: null, urgency: null })], nextCursor: null })
      }),
    )
    renderApp('/calls', signedIn)

    expect(within((await rows())[0]!).getByText('Order placed')).toBeInTheDocument()
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Outcome' }), 'Order placed')
    await waitFor(() => expect(asked.at(-1)).toContain('outcome=order_placed'))
  })

  it('marks a call flagged for safety review after it ended', async () => {
    server.use(...memberHandlers(), listReturns(call({ outcome: 'info_only', safetyFlags: ['safety_review'] })))

    renderApp('/calls', signedIn)

    const [row] = await rows()
    expect(within(row!).getByText('Safety review')).toBeVisible()
    expect(within(row!).getByText('Info only')).toBeVisible()
  })

  it('keeps the warning icon out of what screen readers announce', async () => {
    server.use(...memberHandlers(), listReturns(call({ outcome: 'safety_escalated', safetyFlags: ['life_safety'] })))

    renderApp('/calls', signedIn)

    const [row] = await rows()
    expect(within(row!).getByText('Safety escalation').querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
  })

  // dashboard-web spec: "No conversations"
  it('shows an empty-state message instead of a table', async () => {
    server.use(...memberHandlers(), listReturns())

    renderApp('/calls', signedIn)

    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
  })

  it('shows a loading state until the calls arrive', async () => {
    let release!: () => void
    const gate = new Promise<void>((resolve) => (release = resolve))
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations', async () => {
        await gate
        return HttpResponse.json({ items: [], nextCursor: null })
      }),
    )

    renderApp('/calls', signedIn)

    expect(await screen.findByText('Loading calls…')).toBeInTheDocument()
    release()
    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
    expect(screen.queryByText('Loading calls…')).not.toBeInTheDocument()
  })

  // dashboard-web spec: "API error"
  it('shows an error with a retry action that loads the calls', async () => {
    let failures = 1
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations', () =>
        failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json({ items: [call()], nextCursor: null }),
      ),
    )

    renderApp('/calls', signedIn)

    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Your calls could not be loaded.')
    await userEvent.click(within(alert).getByRole('button', { name: 'Try again' }))

    expect(await rows()).toHaveLength(1)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('loads the next page with the cursor', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations', ({ request }) =>
        new URL(request.url).searchParams.get('cursor') === 'page-2'
          ? HttpResponse.json({ items: [call({ id: 'older' })], nextCursor: null })
          : HttpResponse.json({ items: [call({ id: 'newer' })], nextCursor: 'page-2' }),
      ),
    )

    renderApp('/calls', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Load more' }))

    await waitFor(async () => expect(await rows()).toHaveLength(2))
    expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument()
  })

  it('shows the business name in the header', async () => {
    server.use(...memberHandlers(), listReturns())

    renderApp('/calls', signedIn)

    expect(await screen.findByText('Main Street Home Services')).toBeInTheDocument()
  })

  it('offers a retry when the business cannot be loaded', async () => {
    let failures = 1
    server.use(
      sessionHandler(),
      http.get('/api/me', () => (failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json({ ...demoBusiness, businessName: null, timeZone: null }))),
      listReturns(),
    )

    renderApp('/calls', signedIn)

    await userEvent.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Try again' }))

    expect(await screen.findByText(/No calls yet/)).toBeInTheDocument()
  })

  // --- dashboard-redesign task 2.3: search and filters (call-search spec) ---

  /** Answers the list and records each request's query string. */
  function recordingList(seen: string[], items: ReturnType<typeof call>[] = [call()], extra: Record<string, unknown> = {}) {
    return http.get('/api/conversations', ({ request }) => {
      seen.push(new URL(request.url).search)
      return HttpResponse.json({ items, nextCursor: null, ...extra })
    })
  }

  it('keeps filters in the address, so a reload shows the same filtered list', async () => {
    const seen: string[] = []
    server.use(...memberHandlers(), recordingList(seen))

    renderApp('/calls?safety=true&outcome=booked&q=ram', signedIn)

    await rows()
    expect(seen[0]).toBe('?q=ram&outcome=booked&safety=true')
    expect(screen.getByRole('checkbox', { name: 'Safety only' })).toBeChecked()
    expect(screen.getByRole('combobox', { name: 'Outcome' })).toHaveValue('booked')
    expect(screen.getByRole('searchbox', { name: 'Search calls' })).toHaveValue('ram')
    expect(screen.getByRole('button', { name: 'Clear filters' })).toBeInTheDocument()
  })

  it('searches when the search is submitted, and filters when a filter changes', async () => {
    const seen: string[] = []
    server.use(...memberHandlers(), recordingList(seen))
    renderApp('/calls', signedIn)
    await rows()

    await userEvent.type(screen.getByRole('searchbox', { name: 'Search calls' }), '6295{Enter}')
    await waitFor(() => expect(seen.at(-1)).toBe('?q=6295'))

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Urgency' }), 'urgent')
    await waitFor(() => expect(seen.at(-1)).toBe('?q=6295&urgency=urgent'))
  })

  it('clears every filter with one action', async () => {
    const seen: string[] = []
    server.use(...memberHandlers(), recordingList(seen))
    renderApp('/calls?q=ram&safety=true', signedIn)
    await rows()

    await userEvent.click(screen.getByRole('button', { name: 'Clear filters' }))

    await waitFor(() => expect(seen.at(-1)).toBe(''))
    expect(screen.getByRole('searchbox', { name: 'Search calls' })).toHaveValue('')
    expect(screen.queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument()
  })

  it('says when no call matches the filters', async () => {
    server.use(...memberHandlers(), listReturns())

    renderApp('/calls?q=nobody', signedIn)

    expect(await screen.findByText('No calls match these filters.')).toBeInTheDocument()
    expect(screen.queryByText(/No calls yet/)).not.toBeInTheDocument()
  })

  // call-search spec "Older calls not searched"
  it('says when the search stopped at the limit and offers to search older calls', async () => {
    server.use(...memberHandlers(), http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: 'c1', scanLimitReached: true })))

    renderApp('/calls?q=ram', signedIn)

    expect(await screen.findByText('Only your most recent calls were searched so far.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Search older calls' })).toBeInTheDocument()
  })
})
