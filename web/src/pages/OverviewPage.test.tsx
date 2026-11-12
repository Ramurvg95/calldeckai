import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { call, memberHandlers, overview, overviewHandler, restaurantBusiness } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const busyWeek = overview({
  today: { calls: 2, booked: 1, callbacks: 1, safety: 0, abandoned: 0, afterHours: 1, averageReplyMs: 2100 },
  week: { calls: 7, booked: 3, callbacks: 2, safety: 1, abandoned: 1, afterHours: 2, averageReplyMs: 2500 },
  perDay: [
    { date: '2026-11-24', calls: 1 },
    { date: '2026-11-25', calls: 1 },
    { date: '2026-11-26', calls: 0 },
    { date: '2026-11-27', calls: 1 },
    { date: '2026-11-28', calls: 2 },
    { date: '2026-11-29', calls: 0 },
    { date: '2026-11-30', calls: 2 },
  ],
  followUp: [
    { id: 'conv-ram', startedAtUtc: '2026-11-30T15:00:00Z', reason: 'callback_requested', callerName: 'Ram', callerNumber: '***6295', problem: 'Active water leak' },
    { id: 'conv-gas', startedAtUtc: '2026-11-28T15:00:00Z', reason: 'safety_escalated', callerName: null, callerNumber: '***0123', problem: null },
  ],
  recent: [call({ id: 'conv-ram', callerName: 'Ram', problem: 'Active water leak', outcome: 'lead_captured' })],
})

// dashboard-redesign task 4.2: the overview page (business-overview spec).
describe('overview', () => {
  it('is the home page and shows the week with today beside each figure', async () => {
    server.use(...memberHandlers(), overviewHandler(busyWeek))
    renderApp('/', signedIn)

    const figures = within(await screen.findByRole('group', { name: 'Last 7 days' }))

    const value = (label: string) => figures.getByText(label).closest('div')!.parentElement!.querySelector('dd')!.textContent
    expect(value('Calls')).toBe('7')
    expect(value('Booked')).toBe('3')
    expect(value('Callback requests')).toBe('2')
    expect(value('Safety escalations')).toBe('1')
    expect(value('After hours')).toBe('2')
    expect(value('Average reply')).toBe('2.5 s')
    expect(figures.getByText('2 today · 1 hung up')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Overview' })).toHaveAttribute('aria-current', 'page')
  })

  // spec "A quiet day" and "the chart's numbers are available to screen readers"
  // phone-ordering task 5.1 (design P7): a restaurant's handled calls are its orders.
  it('names the handled figure "Orders placed" for a restaurant', async () => {
    server.use(...memberHandlers(restaurantBusiness), overviewHandler(busyWeek))
    renderApp('/', signedIn)

    const figures = within(await screen.findByRole('group', { name: 'Last 7 days' }))
    expect(figures.getByText('Orders placed').closest('div')!.parentElement!.querySelector('dd')!.textContent).toBe('3')
    expect(figures.queryByText('Booked')).not.toBeInTheDocument()
  })

  it('shows calls per day, quiet days included, also as a table', async () => {
    server.use(...memberHandlers(), overviewHandler(busyWeek))
    renderApp('/', signedIn)

    const chart = within(await screen.findByRole('region', { name: 'Calls per day' }))

    expect(chart.getByRole('img', { name: 'Thursday, November 26: 0 calls' })).toBeInTheDocument()
    expect(chart.getByRole('img', { name: 'Saturday, November 28: 2 calls' })).toBeInTheDocument()
    const rows = within(chart.getByRole('table', { name: 'Calls per day, last 7 days' })).getAllByRole('row').slice(1)
    expect(rows.map((r) => r.textContent)).toEqual([
      'Tuesday, November 241',
      'Wednesday, November 251',
      'Thursday, November 260',
      'Friday, November 271',
      'Saturday, November 282',
      'Sunday, November 290',
      'Monday, November 302',
    ])
  })

  it("shows a column's value on hover and keyboard focus", async () => {
    server.use(...memberHandlers(), overviewHandler(busyWeek))
    renderApp('/', signedIn)
    const column = await screen.findByRole('img', { name: 'Thursday, November 26: 0 calls' })

    column.focus()
    expect(await screen.findByText('0 calls')).toBeInTheDocument()

    column.blur()
    await waitFor(() => expect(screen.queryByText('0 calls')).not.toBeInTheDocument())
  })

  // spec "Callback request listed"
  it('lists the calls that need follow-up, each with its reason and a link', async () => {
    server.use(...memberHandlers(), overviewHandler(busyWeek))
    renderApp('/', signedIn)

    const list = within(await screen.findByRole('region', { name: 'Needs follow-up' }))
    const [ram, gas] = list.getAllByRole('link')

    expect(ram).toHaveAttribute('href', '/conversations/conv-ram')
    expect(within(ram!).getByText('Ram')).toBeInTheDocument()
    expect(within(ram!).getByText('Callback requested')).toBeInTheDocument()
    expect(within(gas!).getByText('***0123')).toBeInTheDocument()
    expect(within(gas!).getByText('Safety escalation')).toBeInTheDocument()
  })

  it('says when nothing needs follow-up, and links to all calls', async () => {
    server.use(...memberHandlers(), overviewHandler({ ...busyWeek, followUp: [] }))
    renderApp('/', signedIn)

    expect(await screen.findByText('Nothing to follow up this week.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'View all calls' })).toHaveAttribute('href', '/calls')
  })

  // spec "New business"
  it('shows a friendly empty state for a business without calls', async () => {
    server.use(...memberHandlers(), overviewHandler())
    renderApp('/', signedIn)

    expect(await screen.findByText('No calls yet.')).toBeInTheDocument()
    expect(screen.getByText(/Call your assistant's number to try it./)).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Calls per day' })).not.toBeInTheDocument()
  })

  it('names the business number in the empty state when it is known', async () => {
    server.use(...memberHandlers(), overviewHandler(overview({ businessNumber: '+14016846065' })))
    renderApp('/', signedIn)

    expect(await screen.findByText(/Call \+14016846065 to try it./)).toBeInTheDocument()
  })

  it('offers a retry when the overview cannot be loaded', async () => {
    let failures = 1
    server.use(
      ...memberHandlers(),
      http.get('/api/overview', () => (failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json(busyWeek))),
    )
    renderApp('/', signedIn)

    await userEvent.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Try again' }))

    expect(await screen.findByRole('region', { name: 'Needs follow-up' })).toBeInTheDocument()
  })
})
