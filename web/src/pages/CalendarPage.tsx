import { useEffect, useState } from 'react'
import { useSearchParams } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CalendarInfo, CalendarStatus } from '../api/types.ts'

type PageState = { status: 'loading' } | { status: 'error' } | { status: 'ready'; calendar: CalendarStatus }

/** What the consent redirect reported (`/calendar?result=…`). */
const results: Record<string, { tone: 'ok' | 'problem'; text: string }> = {
  connected: { tone: 'ok', text: 'Your calendar is connected.' },
  declined: { tone: 'problem', text: 'The calendar was not connected: access was not allowed.' },
  expired: { tone: 'problem', text: 'The connection took too long or was already used. Please try again.' },
  failed: { tone: 'problem', text: 'The calendar could not be connected. Please try again.' },
}

/**
 * The business's calendar (calendar-integration spec): connect, choose which calendar, see when it needs reconnecting,
 * disconnect. While connected, the assistant offers only times that are free in it and adds every booking to it.
 */
export function CalendarPage() {
  const api = useApi()
  const [params] = useSearchParams()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<PageState>({ status: 'loading' })
  const [calendars, setCalendars] = useState<CalendarInfo[] | null>(null)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [confirmingDisconnect, setConfirmingDisconnect] = useState(false)
  const result = results[params.get('result') ?? '']

  useEffect(() => {
    const controller = new AbortController()
    api.getCalendar({ signal: controller.signal }).then(
      (calendar) => setState({ status: 'ready', calendar }),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setState({ status: 'error' })
        }
      },
    )
    return () => controller.abort()
  }, [api, attempt])

  const connected = state.status === 'ready' && state.calendar.connected && state.calendar.status === 'connected'

  useEffect(() => {
    if (!connected) {
      return
    }
    const controller = new AbortController()
    api.listCalendars({ signal: controller.signal }).then(setCalendars, () => setCalendars(null))
    return () => controller.abort()
  }, [api, connected])

  async function act(action: () => Promise<void>, failure: string) {
    setBusy(true)
    setProblem(null)
    try {
      await action()
    } catch (error) {
      if (!(error instanceof UnauthorizedError)) {
        setProblem(failure)
      }
    } finally {
      setBusy(false)
    }
  }

  const connect = () =>
    act(async () => {
      const { authorizationUrl } = await api.connectCalendar()
      window.location.assign(authorizationUrl)
    }, 'The connection could not be started. Please try again.')

  const choose = (calendarId: string) =>
    act(async () => {
      const calendar = await api.chooseCalendar(calendarId)
      setState({ status: 'ready', calendar })
    }, 'That calendar could not be chosen.')

  const disconnect = () =>
    act(async () => {
      await api.disconnectCalendar()
      setConfirmingDisconnect(false)
      setCalendars(null)
      setAttempt((n) => n + 1)
    }, 'The calendar could not be disconnected.')

  return (
    <section className="space-y-4">
      <h2 className="text-xl font-semibold">Calendar</h2>

      {result && (
        <p role="status" className={result.tone === 'ok' ? 'rounded border border-green-300 bg-green-50 p-3 text-green-900' : 'rounded border border-amber-300 bg-amber-50 p-3 text-amber-900'}>
          {result.text}
        </p>
      )}

      {problem && (
        <p role="alert" className="text-red-800">
          {problem}
        </p>
      )}

      {state.status === 'loading' && (
        <p role="status" className="text-slate-600">
          Loading calendar…
        </p>
      )}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded border border-red-200 bg-red-50 p-4">
          <p className="text-red-800">The calendar settings could not be loaded.</p>
          <button
            type="button"
            onClick={() => {
              setState({ status: 'loading' })
              setAttempt((n) => n + 1)
            }}
            className="rounded border border-slate-300 bg-white px-3 py-1"
          >
            Try again
          </button>
        </div>
      )}

      {state.status === 'ready' && !state.calendar.connected && (
        <div className="space-y-3 rounded border border-slate-200 bg-white p-4">
          <p>
            No calendar is connected. Calls are booked into the assistant&apos;s own schedule, which does not know about
            appointments you add elsewhere.
          </p>
          <button type="button" disabled={busy} onClick={() => void connect()} className="rounded bg-slate-900 px-4 py-2 text-white disabled:opacity-50">
            Connect Google Calendar
          </button>
        </div>
      )}

      {state.status === 'ready' && state.calendar.connected && state.calendar.status === 'reconnect_needed' && (
        <div role="alert" className="space-y-3 rounded border-l-4 border-red-600 bg-red-50 p-4">
          <p className="font-medium text-red-900">Reconnect needed</p>
          <p className="text-red-900">
            Google no longer accepts the saved access to {state.calendar.calendarName ?? 'your calendar'}. Until you reconnect,
            callers are offered a callback instead of a booking.
          </p>
          <button type="button" disabled={busy} onClick={() => void connect()} className="rounded bg-slate-900 px-4 py-2 text-white disabled:opacity-50">
            Reconnect Google Calendar
          </button>
        </div>
      )}

      {state.status === 'ready' && connected && (
        <div className="space-y-4 rounded border border-slate-200 bg-white p-4">
          <p>
            Connected to <strong>{state.calendar.calendarName ?? state.calendar.calendarId}</strong>. Callers are offered only
            times that are free in it, and every booking is added to it.
          </p>

          {calendars && calendars.length > 1 && (
            <label className="block">
              <span className="block text-sm font-medium">Calendar used for bookings</span>
              <select
                value={state.calendar.calendarId ?? ''}
                disabled={busy}
                onChange={(e) => void choose(e.target.value)}
                className="mt-1 rounded border border-slate-300 p-2"
              >
                {calendars.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                    {c.primary ? ' (main)' : ''}
                  </option>
                ))}
              </select>
            </label>
          )}

          {!confirmingDisconnect ? (
            <button type="button" disabled={busy} onClick={() => setConfirmingDisconnect(true)} className="rounded border border-slate-300 px-3 py-1">
              Disconnect
            </button>
          ) : (
            <div className="flex items-center gap-3">
              <span>Disconnect the calendar? New bookings will no longer be added to it.</span>
              <button type="button" disabled={busy} onClick={() => void disconnect()} className="rounded bg-red-700 px-3 py-1 text-white">
                Yes, disconnect
              </button>
              <button type="button" disabled={busy} onClick={() => setConfirmingDisconnect(false)} className="rounded border border-slate-300 px-3 py-1">
                Cancel
              </button>
            </div>
          )}
        </div>
      )}
    </section>
  )
}
