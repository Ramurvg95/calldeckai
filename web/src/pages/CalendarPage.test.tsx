import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { CalendarInfo, CalendarStatus } from '../api/types.ts'
import { memberHandlers } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const notConnected: CalendarStatus = { connected: false, provider: null, calendarId: null, calendarName: null, status: null, connectedAtUtc: null }

const connected: CalendarStatus = {
  connected: true,
  provider: 'google',
  calendarId: 'owner@example.com',
  calendarName: 'Main Street jobs',
  status: 'connected',
  connectedAtUtc: '2026-11-08T12:00:00Z',
}

const calendars: CalendarInfo[] = [
  { id: 'owner@example.com', name: 'Main Street jobs', primary: true },
  { id: 'team@group.calendar.google.com', name: 'Team', primary: false },
]

function calendarReturns(status: CalendarStatus) {
  return http.get('/api/calendar', () => HttpResponse.json(status))
}

afterEach(() => vi.restoreAllMocks())

describe('calendar page', () => {
  it('offers to connect when no calendar is connected, and sends the member to the consent page', async () => {
    const assign = vi.fn()
    vi.spyOn(window, 'location', 'get').mockReturnValue({ ...window.location, assign })
    server.use(...memberHandlers(), calendarReturns(notConnected), http.post('/api/calendar/connect', () => HttpResponse.json({ authorizationUrl: 'https://accounts.google.com/o/oauth2/v2/auth?state=s1' })))

    renderApp('/calendar', signedIn)
    await userEvent.click(await screen.findByRole('button', { name: 'Connect Google Calendar' }))

    await waitFor(() => expect(assign).toHaveBeenCalledWith('https://accounts.google.com/o/oauth2/v2/auth?state=s1'))
  })

  it('shows the connected calendar and lets the member choose another one', async () => {
    let chosen: unknown
    server.use(
      ...memberHandlers(),
      calendarReturns(connected),
      http.get('/api/calendar/calendars', () => HttpResponse.json(calendars)),
      http.put('/api/calendar', async ({ request }) => {
        chosen = await request.json()
        return HttpResponse.json({ ...connected, calendarId: 'team@group.calendar.google.com', calendarName: 'Team' })
      }),
    )

    renderApp('/calendar', signedIn)
    expect(await screen.findByText('Main Street jobs', { selector: 'strong' })).toBeInTheDocument()
    await userEvent.selectOptions(await screen.findByLabelText('Calendar used for bookings'), 'team@group.calendar.google.com')

    await waitFor(() => expect(chosen).toEqual({ calendarId: 'team@group.calendar.google.com' }))
    expect(await screen.findByText('Team', { selector: 'strong' })).toBeInTheDocument()
  })

  it('makes a connection that needs reconnecting visible', async () => {
    server.use(...memberHandlers(), calendarReturns({ ...connected, status: 'reconnect_needed' }))

    renderApp('/calendar', signedIn)

    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Reconnect needed')
    expect(alert).toHaveTextContent('callers are offered a callback instead of a booking')
    expect(screen.getByRole('button', { name: 'Reconnect Google Calendar' })).toBeInTheDocument()
    // Not also shown as working:
    expect(screen.queryByText(/Connected to/)).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Disconnect' })).not.toBeInTheDocument()
  })

  it.each([
    ['connected', 'Your calendar is connected.'],
    ['declined', 'access was not allowed'],
    ['expired', 'took too long or was already used'],
    ['failed', 'could not be connected'],
  ])('reports the consent result "%s"', async (result, text) => {
    server.use(...memberHandlers(), calendarReturns(result === 'connected' ? connected : notConnected), http.get('/api/calendar/calendars', () => HttpResponse.json(calendars)))

    renderApp(`/calendar?result=${result}`, signedIn)

    expect(await screen.findByText(new RegExp(text))).toBeInTheDocument()
  })

  it('disconnects only after a second confirmation', async () => {
    let deleted = 0
    let status = connected
    server.use(
      ...memberHandlers(),
      http.get('/api/calendar', () => HttpResponse.json(status)),
      http.get('/api/calendar/calendars', () => HttpResponse.json(calendars)),
      http.delete('/api/calendar', () => {
        deleted++
        status = notConnected
        return new HttpResponse(null, { status: 204 })
      }),
    )

    renderApp('/calendar', signedIn)
    await userEvent.click(await screen.findByRole('button', { name: 'Disconnect' }))
    expect(deleted).toBe(0)
    await userEvent.click(screen.getByRole('button', { name: 'Yes, disconnect' }))

    expect(await screen.findByRole('button', { name: 'Connect Google Calendar' })).toBeInTheDocument()
    expect(deleted).toBe(1)
  })

  it('shows an error with a retry when the settings cannot be loaded', async () => {
    let calls = 0
    server.use(
      ...memberHandlers(),
      http.get('/api/calendar', () => (++calls === 1 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json(notConnected))),
    )

    renderApp('/calendar', signedIn)
    expect(await screen.findByText('The calendar settings could not be loaded.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }))

    expect(await screen.findByRole('button', { name: 'Connect Google Calendar' })).toBeInTheDocument()
  })

  it('is reachable from the header', async () => {
    server.use(...memberHandlers(), http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null })), calendarReturns(notConnected))

    renderApp('/calls', signedIn)
    await userEvent.click(await screen.findByRole('link', { name: 'Calendar' }))

    expect(await screen.findByRole('heading', { name: 'Calendar' })).toBeInTheDocument()
  })
})
