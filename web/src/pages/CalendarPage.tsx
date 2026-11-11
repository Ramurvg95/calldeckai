import { useEffect, useState } from 'react'
import { useSearchParams } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CalendarInfo, CalendarStatus } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'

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
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Calendar</h1>
        <p className="mt-1 text-sm text-slate-600">Connect the calendar your team works from, so callers are only offered free times.</p>
      </header>

      {result && (
        <p
          role="status"
          className={`flex items-start gap-2 rounded-xl border p-4 text-sm ${result.tone === 'ok' ? 'border-success-border bg-success-bg text-success-fg' : 'border-urgent-border bg-urgent-bg text-urgent-fg'}`}
        >
          <Icon name={result.tone === 'ok' ? 'check' : 'alert'} className="mt-0.5 h-4 w-4" />
          {result.text}
        </p>
      )}

      {problem && (
        <p role="alert" className="rounded-xl border border-safety-border bg-safety-bg p-4 text-sm text-safety-fg">
          {problem}
        </p>
      )}

      {state.status === 'loading' && <Skeleton label="Loading calendar…" />}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
          <p className="text-safety-fg">The calendar settings could not be loaded.</p>
          <Button
            onClick={() => {
              setState({ status: 'loading' })
              setAttempt((n) => n + 1)
            }}
          >
            Try again
          </Button>
        </div>
      )}

      {state.status === 'ready' && !state.calendar.connected && (
        <Card>
          <div className="flex flex-col gap-5 sm:flex-row sm:items-center">
            <span className="flex h-12 w-12 shrink-0 items-center justify-center rounded-xl bg-brand-50 text-brand-600">
              <Icon name="calendar" className="h-6 w-6" />
            </span>
            <p className="flex-1 text-slate-700">
              No calendar is connected. Calls are booked into the assistant&apos;s own schedule, which does not know about
              appointments you add elsewhere.
            </p>
            <Button variant="primary" disabled={busy} onClick={() => void connect()}>
              Connect Google Calendar
            </Button>
          </div>
        </Card>
      )}

      {state.status === 'ready' && state.calendar.connected && state.calendar.status === 'reconnect_needed' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5 shadow-[inset_3px_0_0_var(--color-safety-fg)]">
          <p className="font-semibold text-safety-fg">Reconnect needed</p>
          <p className="text-safety-fg">
            Google no longer accepts the saved access to {state.calendar.calendarName ?? 'your calendar'}. Until you reconnect,
            callers are offered a callback instead of a booking.
          </p>
          <Button variant="primary" disabled={busy} onClick={() => void connect()}>
            Reconnect Google Calendar
          </Button>
        </div>
      )}

      {state.status === 'ready' && connected && (
        <Card>
          <div className="space-y-5">
            <div className="flex items-start gap-4">
              <span className="flex h-12 w-12 shrink-0 items-center justify-center rounded-xl bg-success-bg text-success-fg">
                <Icon name="check" className="h-6 w-6" />
              </span>
              <p className="text-slate-700">
                Connected to <strong className="text-slate-900">{state.calendar.calendarName ?? state.calendar.calendarId}</strong>.
                Callers are offered only times that are free in it, and every booking is added to it.
              </p>
            </div>

            {calendars && calendars.length > 1 && (
              <label className="block">
                <span className="block text-sm font-medium text-slate-700">Calendar used for bookings</span>
                <select
                  value={state.calendar.calendarId ?? ''}
                  disabled={busy}
                  onChange={(e) => void choose(e.target.value)}
                  className="mt-1.5 rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm"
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

            <div className="border-t border-slate-100 pt-4">
              {!confirmingDisconnect ? (
                <Button disabled={busy} onClick={() => setConfirmingDisconnect(true)}>
                  Disconnect
                </Button>
              ) : (
                <div className="flex flex-wrap items-center gap-3">
                  <span className="text-sm text-slate-700">Disconnect the calendar? New bookings will no longer be added to it.</span>
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void disconnect()}
                    className="rounded-lg bg-safety-fg px-3.5 py-2 text-sm font-medium text-white shadow-sm hover:opacity-90"
                  >
                    Yes, disconnect
                  </button>
                  <Button variant="ghost" disabled={busy} onClick={() => setConfirmingDisconnect(false)}>
                    Cancel
                  </Button>
                </div>
              )}
            </div>
          </div>
        </Card>
      )}
    </section>
  )
}
