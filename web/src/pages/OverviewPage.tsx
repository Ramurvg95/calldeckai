import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { FollowUpCall, FollowUpReason, Overview, OverviewFigures } from '../api/types.ts'
import { useBusiness } from '../business/context.ts'
import { Button, ButtonLink } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { DayBars } from '../components/DayBars.tsx'
import { EmptyState } from '../components/EmptyState.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { Stat } from '../components/Stat.tsx'
import { OutcomePill, SafetyPill, StatusPill, type Tone } from '../components/StatusPill.tsx'
import { formatLocalDateTime, safetyLevel } from '../format.ts'

type OverviewState = { status: 'loading' } | { status: 'error' } | { status: 'ready'; overview: Overview }

const reasons: Record<FollowUpReason, { label: string; tone: Tone }> = {
  safety_escalated: { label: 'Safety escalation', tone: 'safety' },
  transfer_not_answered: { label: 'Transfer not answered', tone: 'urgent' },
  alert_not_sent: { label: 'Alert email not sent', tone: 'urgent' },
  callback_requested: { label: 'Callback requested', tone: 'info' },
}

function seconds(ms: number | null): string {
  return ms === null ? '—' : `${(ms / 1000).toFixed(1)} s`
}

/** The home page (business-overview spec): what happened today and this week, and what needs the owner. */
export function OverviewPage() {
  const api = useApi()
  const { businessName } = useBusiness()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<OverviewState>({ status: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    api.getOverview({ signal: controller.signal }).then(
      (overview) => setState({ status: 'ready', overview }),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setState({ status: 'error' })
        }
      },
    )
    return () => controller.abort()
  }, [api, attempt])

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Overview</h1>
        <p className="mt-1 text-sm text-slate-600">
          {businessName ? `${businessName}: today and the last 7 days.` : 'Today and the last 7 days.'}
        </p>
      </header>

      {state.status === 'loading' && <Skeleton label="Loading overview…" lines={6} />}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
          <p className="text-safety-fg">The overview could not be loaded.</p>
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

      {state.status === 'ready' && <OverviewContent overview={state.overview} />}
    </section>
  )
}

function OverviewContent({ overview }: { overview: Overview }) {
  const { businessType } = useBusiness()
  if (overview.week.calls === 0 && overview.recent.length === 0) {
    return (
      <div className="rounded-xl border border-dashed border-slate-300 bg-white">
        <EmptyState title="No calls yet.">
          When your assistant answers its first call, it appears here.{' '}
          {overview.businessNumber ? `Call ${overview.businessNumber} to try it.` : "Call your assistant's number to try it."}
        </EmptyState>
      </div>
    )
  }

  return (
    <>
      <Figures week={overview.week} today={overview.today} restaurant={businessType === 'restaurant'} />
      <div className="grid grid-cols-1 gap-6 lg:grid-cols-3">
        <Card title="Calls per day" className="lg:col-span-2">
          <DayBars days={overview.perDay} title="Calls per day, last 7 days" />
        </Card>
        <FollowUp calls={overview.followUp} timeZone={overview.timeZone} />
      </div>
      <Recent overview={overview} />
    </>
  )
}

/** The headline figures for the week, with today's count beside each (spec "The overview shows the period's headline figures"). */
function Figures({ week, today, restaurant }: { week: OverviewFigures; today: OverviewFigures; restaurant: boolean }) {
  return (
    <div role="group" aria-label="Last 7 days">
      <dl className="grid grid-cols-2 gap-4 md:grid-cols-3 xl:grid-cols-6">
        <Stat label="Calls" value={String(week.calls)} hint={`${today.calls} today · ${week.abandoned} hung up`} icon="phone" />
        {/* A restaurant's handled calls are its orders (phone-ordering design P7); the server counts both in "booked". */}
        <Stat label={restaurant ? 'Orders placed' : 'Booked'} value={String(week.booked)} hint={`${today.booked} today`} icon="calendar" tone="success" />
        <Stat label="Callback requests" value={String(week.callbacks)} hint={`${today.callbacks} today`} icon="message" />
        <Stat label="Safety escalations" value={String(week.safety)} hint={`${today.safety} today`} icon="alert" tone="safety" />
        <Stat label="After hours" value={String(week.afterHours)} hint={`${today.afterHours} today, outside opening hours`} icon="clock" tone="urgent" />
        <Stat label="Average reply" value={seconds(week.averageReplyMs)} hint="Time callers wait for each answer" icon="clock" />
      </dl>
    </div>
  )
}

function FollowUp({ calls, timeZone }: { calls: FollowUpCall[]; timeZone: string | null }) {
  return (
    <Card title="Needs follow-up" padded={false}>
      {calls.length === 0 ? (
        <p className="flex items-center gap-2 px-5 py-6 text-sm text-slate-600">
          <Icon name="check" className="h-4 w-4 text-success-fg" />
          Nothing to follow up this week.
        </p>
      ) : (
        <ul className="divide-y divide-slate-100">
          {calls.map((call) => (
            <li key={call.id}>
              <Link to={`/conversations/${encodeURIComponent(call.id)}`} className="flex items-start justify-between gap-3 px-5 py-3 hover:bg-slate-50">
                <span className="min-w-0">
                  <span className="block truncate text-sm font-medium text-slate-900">{call.callerName ?? call.callerNumber}</span>
                  <span className="block truncate text-xs text-slate-500">
                    {[call.problem, formatLocalDateTime(call.startedAtUtc, timeZone)].filter(Boolean).join(' · ')}
                  </span>
                </span>
                <StatusPill tone={reasons[call.reason].tone} label={reasons[call.reason].label} />
              </Link>
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}

function Recent({ overview }: { overview: Overview }) {
  return (
    <Card
      title="Latest calls"
      padded={false}
      actions={
        <ButtonLink to="/calls" variant="ghost">
          View all calls
        </ButtonLink>
      }
    >
      <ul className="divide-y divide-slate-100">
        {overview.recent.map((call) => (
          <li key={call.id}>
            <Link to={`/conversations/${encodeURIComponent(call.id)}`} className="flex flex-wrap items-center justify-between gap-3 px-5 py-3 hover:bg-slate-50">
              <span className="min-w-0">
                <span className="block text-sm font-medium text-slate-900">
                  {call.callerName ?? call.callerNumber}
                  {call.problem && <span className="font-normal text-slate-500"> · {call.problem}</span>}
                </span>
                <span className="block text-xs text-slate-500">{formatLocalDateTime(call.startedAtUtc, overview.timeZone)}</span>
              </span>
              <span className="flex items-center gap-1.5">
                {call.outcome !== 'safety_escalated' && <OutcomePill outcome={call.outcome} />}
                <SafetyPill level={safetyLevel(call)} />
              </span>
            </Link>
          </li>
        ))}
      </ul>
    </Card>
  )
}
