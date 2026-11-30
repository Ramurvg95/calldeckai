import { useEffect, useState } from 'react'
import { PhoneLink } from '../orders/PhoneLink.tsx'
import { Link, useParams } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type {
  CallLatency,
  CallTransfer,
  ConversationDetail,
  ConversationNotification,
  LinkedAppointment,
  LinkedLead,
  LinkedOrder,
  ServiceSummary,
  TranscriptTurn,
} from '../api/types.ts'
import { useBusiness } from '../business/context.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { EmptyState } from '../components/EmptyState.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { OutcomePill, SafetyPill, StatusPill, UrgencyPill } from '../components/StatusPill.tsx'
import { formatDuration, formatLocalClock, formatLocalDateTime, formatMoney, formatOffset, safetyLevel, tradeLabel, urgencyLabel, words } from '../format.ts'

type DetailState = { status: 'loading' } | { status: 'not-found' } | { status: 'error' } | { status: 'ready'; call: ConversationDetail }

/** One call in full (dashboard-web spec: summary, transcript, outcome, flags, linked records, not found). */
export function ConversationDetailPage() {
  const api = useApi()
  const { timeZone } = useBusiness()
  const { id = '' } = useParams()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<DetailState>({ status: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    api.getConversation(id, { signal: controller.signal }).then(
      (call) => setState({ status: 'ready', call }),
      (failure: unknown) => {
        if (failure instanceof UnauthorizedError || controller.signal.aborted) {
          return
        }
        setState(failure instanceof ApiError && failure.status === 404 ? { status: 'not-found' } : { status: 'error' })
      },
    )
    return () => controller.abort()
  }, [api, id, attempt])

  return (
    <section className="space-y-6">
      <Link to="/calls" className="inline-flex items-center gap-1 text-sm font-medium text-slate-600 hover:text-slate-900">
        <Icon name="chevronLeft" className="h-4 w-4" />
        All calls
      </Link>

      {state.status === 'loading' && <Skeleton label="Loading call…" lines={6} />}

      {state.status === 'not-found' && (
        <div className="rounded-xl border border-slate-200 bg-white">
          <EmptyState icon="search" title="This call was not found." />
        </div>
      )}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
          <p className="text-safety-fg">This call could not be loaded.</p>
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

      {state.status === 'ready' && <CallDetail call={state.call} timeZone={timeZone} />}
    </section>
  )
}

/** Header, then two columns: what was said (main) and what came of it (side) (dashboard-redesign design V5). */
function CallDetail({ call, timeZone }: { call: ConversationDetail; timeZone: string | null }) {
  const level = safetyLevel(call)
  const emails = call.notifications.filter((n) => !isText(n))
  const texts = call.notifications.filter(isText)

  return (
    <>
      <header className="rounded-xl border border-slate-200 bg-white p-5 shadow-[0_1px_2px_rgba(15,23,42,0.04)] sm:p-6">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h1 className="text-2xl font-semibold tracking-tight">Call on {formatLocalDateTime(call.startedAtUtc, timeZone)}</h1>
            {call.summary?.categoryLabel && (
              <p className="mt-1 text-slate-600">
                {call.summary.categoryLabel} · {tradeLabel(call.summary.trade)}
              </p>
            )}
          </div>
          <div className="flex flex-wrap items-center gap-1.5">
            <SafetyPill level={level} />
            <UrgencyPill urgency={call.summary?.urgency ?? null} />
          </div>
        </div>
        <dl className="mt-5 grid grid-cols-2 gap-4 border-t border-slate-100 pt-4 text-sm sm:grid-cols-3">
          <HeaderField label="Caller" value={call.callerNumber ?? 'Unknown'} />
          <HeaderField label="Duration" value={formatDuration(call.durationSeconds)} />
          <div>
            <dt className="text-xs font-medium tracking-wide text-slate-500 uppercase">Outcome:</dt>
            <dd className="mt-1">
              <OutcomePill outcome={call.outcome} />
            </dd>
          </div>
        </dl>
      </header>

      {level === 'escalated' && (
        <p className="flex items-start gap-3 rounded-xl border border-safety-border bg-safety-bg p-4 text-safety-fg">
          <Icon name="alert" className="mt-0.5 h-5 w-5" />
          <span>
            This call was escalated for safety
            {call.summary?.escalatedRuleId ? ` (${words(call.summary.escalatedRuleId)})` : ''}. The caller was given the safety
            instructions and the call ended. Follow up with the caller.
          </span>
        </p>
      )}
      {level === 'review' && (
        <p className="flex items-start gap-3 rounded-xl border border-urgent-border bg-urgent-bg p-4 text-urgent-fg">
          <Icon name="alert" className="mt-0.5 h-5 w-5" />
          <span>
            Flagged for safety review: a possible danger was mentioned in the call but not escalated during it. Please review
            the transcript and follow up.
          </span>
        </p>
      )}

      <div className="grid grid-cols-1 gap-6 lg:grid-cols-3">
        <div className="space-y-6 lg:col-span-2">
          {call.summary && <Summary summary={call.summary} />}
          <Transcript turns={call.transcript} truncated={call.transcriptTruncated} />
        </div>
        <div className="space-y-6">
          {call.order && <Order order={call.order} />}
          {call.appointment && <Appointment appointment={call.appointment} />}
          {call.lead && <Lead lead={call.lead} />}
          {call.transfer && <Transfer transfer={call.transfer} timeZone={timeZone} />}
          {emails.length > 0 && <Notifications notifications={emails} timeZone={timeZone} />}
          {texts.length > 0 && <CallerTexts texts={texts} timeZone={timeZone} />}
          {call.latency && <CallTiming latency={call.latency} />}
        </div>
      </div>
    </>
  )
}

const alertNames: Record<ConversationNotification['kind'], string> = {
  safety: 'Safety alert',
  urgent_booking: 'Urgent booking alert',
  urgent_callback: 'Urgent callback alert',
  transfer_requested: 'Transfer alert',
  booking_confirmation: 'Booking confirmation',
  callback_confirmation: 'Callback confirmation',
  order_placed: 'Order email',
  order_confirmation: 'Order confirmation',
  order_ready: 'Ready text',
  order_pickup_changed: 'Pickup change email',
  order_pickup_changed_text: 'Pickup change text',
}

function isText(n: ConversationNotification): boolean {
  return n.kind === 'booking_confirmation' || n.kind === 'callback_confirmation' || n.kind === 'order_confirmation' || n.kind === 'order_ready' || n.kind === 'order_pickup_changed_text'
}

const textReasons: Record<string, string> = {
  no_consent: 'the caller did not ask for one',
  opted_out: 'the caller has opted out of texts',
  no_number: 'no number that can receive texts',
  no_sender: 'text sending is not set up',
}

/** One line of the alerts and texts cards: a tick when sent, a warning when it needs attention. */
function DeliveryLine({ ok, children }: { ok: boolean; children: string }) {
  return (
    <li className={`flex items-start gap-2 ${ok ? 'text-slate-700' : 'text-safety-fg'}`}>
      <Icon name={ok ? 'check' : 'alert'} className={`mt-0.5 h-4 w-4 ${ok ? 'text-success-fg' : ''}`} />
      <span>{children}</span>
    </li>
  )
}

/** Confirmation texts to the caller (caller-confirmations spec): sent, not wanted, or failed. */
function CallerTexts({ texts, timeZone }: { texts: ConversationNotification[]; timeZone: string | null }) {
  return (
    <Card title="Texts to the caller">
      <ul className="space-y-2 text-sm">
        {texts.map((n) => (
          <DeliveryLine key={n.kind} ok={n.status !== 'failed'}>
            {`${alertNames[n.kind]}: ${textStatus(n, timeZone)}`}
          </DeliveryLine>
        ))}
      </ul>
    </Card>
  )
}

function textStatus(n: ConversationNotification, timeZone: string | null): string {
  switch (n.status) {
    case 'sent':
      return `Text sent${n.sentAtUtc ? ` at ${formatLocalDateTime(n.sentAtUtc, timeZone)}` : ''}`
    case 'sending':
      return 'Text being sent'
    case 'skipped':
      return `Not sent: ${(n.reason && textReasons[n.reason]) ?? 'not needed'}`
    case 'failed':
      return `Not sent: delivery failed${n.reason ? ` (${words(n.reason)})` : ''}`
  }
}

/** The caller asked for a person (live-transfer spec: "Dashboard shows the transfer"). */
function Transfer({ transfer, timeZone }: { transfer: CallTransfer; timeZone: string | null }) {
  const at = formatLocalDateTime(transfer.atUtc, timeZone)
  const reason = transfer.reason ? ` (${words(transfer.reason)})` : ''
  const followUp = transfer.status !== 'transferring'
  const text = {
    transferring: `Transferred to a person at ${at}.`,
    not_answered: `Transfer to a person at ${at} was not answered${reason}. Call the customer back.`,
    failed: `Transfer to a person at ${at} could not be made${reason}. Call the customer back.`,
    refused: `Asked for a person at ${at}; nobody was available${reason}. A callback was offered.`,
  }[transfer.status]

  return (
    <Card title="Asked for a person">
      <p className={`flex items-start gap-2 text-sm ${followUp ? 'text-safety-fg' : 'text-slate-700'}`}>
        <Icon name="transfer" className="mt-0.5 h-4 w-4" />
        <span>{text}</span>
      </p>
    </Card>
  )
}

/** The email alerts sent to the business for this call, or why they were not (design N5). */
function Notifications({ notifications, timeZone }: { notifications: ConversationNotification[]; timeZone: string | null }) {
  return (
    <Card title="Email alerts">
      <ul className="space-y-2 text-sm">
        {notifications.map((n) => (
          <DeliveryLine key={n.kind} ok={n.status === 'sent'}>
            {`${alertNames[n.kind]}: ${notificationText(n, timeZone)}`}
          </DeliveryLine>
        ))}
      </ul>
    </Card>
  )
}

function notificationText(n: ConversationNotification, timeZone: string | null): string {
  switch (n.status) {
    case 'sent':
      return `Email alert sent ${n.sentAtUtc ? `at ${formatLocalDateTime(n.sentAtUtc, timeZone)} ` : ''}to ${n.recipients} ${n.recipients === 1 ? 'address' : 'addresses'}`
    case 'sending':
      return 'Email alert being sent'
    case 'skipped':
      return n.reason === 'no_address'
        ? 'Email alert not sent: no notification address is set'
        : 'Email alert not sent: email sending is not set up'
    case 'failed':
      return `Email alert not sent: delivery failed${n.reason ? ` (${words(n.reason)})` : ''}`
  }
}

/** How long the caller waited for each reply (smoother-call-turns): "unknown" when the platform did not measure it. */
function CallTiming({ latency }: { latency: CallLatency }) {
  const seconds = (ms: number | null) => (ms === null ? 'unknown' : `${(ms / 1000).toFixed(1)} s`)
  return (
    <Card>
      <p className="flex items-start gap-2 text-sm text-slate-600">
        <Icon name="clock" className="mt-0.5 h-4 w-4 text-slate-400" />
        <span>
          Call timing: average reply {seconds(latency.turnAverageMs)}, slowest {seconds(latency.turnMaxMs)} over {latency.turns}{' '}
          {latency.turns === 1 ? 'reply' : 'replies'} (speech recognition {seconds(latency.transcriberAverageMs)}, end of speech{' '}
          {seconds(latency.endpointingAverageMs)}, AI model {seconds(latency.modelAverageMs)}, voice {seconds(latency.voiceAverageMs)})
        </span>
      </p>
    </Card>
  )
}

function Summary({ summary }: { summary: ServiceSummary }) {
  return (
    <Card title="Intake summary" actions={<StatusPill tone="neutral" label="Customer-reported" />}>
      <p className="mb-3 text-sm text-slate-500">What the caller said. Not a diagnosis.</p>
      <p className="mb-5 text-slate-800">{summary.technicianSummary}</p>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-2 text-sm sm:grid-cols-2">
        <Field label="Trade" value={tradeLabel(summary.trade)} />
        <Field label="Problem" value={summary.categoryLabel ?? '—'} />
        <Field label="Urgency" value={urgencyLabel(summary.urgency)} />
        {summary.answers.map((answer) => (
          <Field
            key={answer.questionId}
            label={capitalise(answer.label)}
            value={`${answer.value ?? 'Not sure'}${answer.uncertain && answer.value ? ' (not sure)' : ''}`}
          />
        ))}
      </dl>
      {summary.unansweredOptional.length > 0 && (
        <p className="mt-4 text-sm text-slate-500">Not answered: {summary.unansweredOptional.map(words).join(', ')}</p>
      )}
    </Card>
  )
}

function Appointment({ appointment }: { appointment: LinkedAppointment }) {
  return (
    <Card title="Appointment booked" actions={<StatusPill tone="success" icon="calendar" label={capitalise(appointment.status)} />}>
      <dl className="space-y-2 text-sm">
        <Field label="When" value={appointment.spoken} />
        <Field label="Status" value={capitalise(appointment.status)} />
        <Field label="Name" value={appointment.customerName} />
        <Field label="Phone" value={appointment.customerPhone} />
        <Field label="Address" value={appointment.serviceAddress} />
      </dl>
    </Card>
  )
}

/** A restaurant call's placed order (phone-ordering design P7): what the kitchen got, allergy notes highlighted. */
function Order({ order }: { order: LinkedOrder }) {
  const rate = `${order.taxRateBasisPoints / 100}%`
  return (
    <Card title={`Order ${order.number}`} actions={<StatusPill tone="success" icon="clock" label={`Pickup ${formatLocalClock(order.pickupLocal)}`} />}>
      <ul className="divide-y divide-slate-100 text-sm">
        {order.lines.map((line, index) => (
          <li key={index} className="py-2.5 first:pt-0">
            <div className="flex justify-between gap-3">
              <span className="font-medium text-slate-900">
                {line.quantity} × {line.itemName}
              </span>
              <span className="text-slate-900 tabular-nums">{formatMoney(line.lineTotalCents)}</span>
            </div>
            {line.choices.length > 0 && <p className="text-slate-600">{line.choices.join(', ')}</p>}
            {line.note &&
              (line.allergy ? (
                <p className="mt-1.5 flex items-start gap-2 rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-safety-fg">
                  <Icon name="alert" className="mt-0.5 h-4 w-4 shrink-0" />
                  <span>
                    <strong>Allergy:</strong> {line.note}. Check with the customer before cooking.
                  </span>
                </p>
              ) : (
                <p className="text-slate-600">Note: {line.note}</p>
              ))}
          </li>
        ))}
      </ul>
      <dl className="mt-3 space-y-1 border-t border-slate-100 pt-3 text-sm">
        <Total label="Subtotal" cents={order.subtotalCents} />
        <Total label={`Tax (${rate})`} cents={order.taxCents} />
        <Total label="Total" cents={order.totalCents} strong />
      </dl>
      <dl className="mt-4 space-y-2 border-t border-slate-100 pt-3 text-sm">
        <Field label="Name" value={order.customerName} />
        <div className="flex flex-wrap items-center gap-2">
          <dt className="shrink-0 text-slate-500">Phone:</dt>
          <dd>
            <PhoneLink phone={order.customerPhone} who={order.customerName} />
          </dd>
        </div>
        <Field label="Payment" value="At pickup" />
      </dl>
    </Card>
  )
}

function Total({ label, cents, strong = false }: { label: string; cents: number; strong?: boolean }) {
  return (
    <div className={`flex justify-between gap-3 ${strong ? 'font-semibold text-slate-900' : 'text-slate-600'}`}>
      <dt>{label}</dt>
      <dd className="tabular-nums">{formatMoney(cents)}</dd>
    </div>
  )
}

function Lead({ lead }: { lead: LinkedLead }) {
  return (
    <Card title="Callback requested">
      <dl className="space-y-2 text-sm">
        <Field label="Name" value={lead.name ?? 'Not given'} />
        <Field label="Phone" value={lead.phone ?? 'Not given'} />
        <Field label="Urgency" value={urgencyLabel(lead.urgency)} />
        <Field label="Address" value={lead.serviceAddress ?? 'Not given'} />
        {lead.description && <Field label="Notes" value={lead.description} />}
      </dl>
    </Card>
  )
}

/** The conversation as messages: the caller on the left, the assistant on the right. */
function Transcript({ turns, truncated }: { turns: TranscriptTurn[]; truncated: boolean }) {
  return (
    <Card title="Transcript">
      {truncated && <p className="mb-4 text-sm text-slate-500">This call was very long: only its most recent part was stored.</p>}
      {turns.length === 0 ? (
        <p className="text-sm text-slate-500">No transcript was stored for this call.</p>
      ) : (
        <ol className="space-y-4">
          {turns.map((turn, index) => {
            const caller = turn.speaker === 'caller'
            return (
              <li key={index} data-speaker={turn.speaker} className={`flex flex-col ${caller ? 'items-start' : 'items-end'}`}>
                <p className="mb-1 flex gap-2 text-xs text-slate-500">
                  <span className="tabular-nums">{formatOffset(turn.offsetSeconds)}</span>
                  <span className="font-medium text-slate-600">{caller ? 'Caller' : 'Assistant'}</span>
                  <span className="sr-only">:</span>
                </p>
                <p
                  className={`max-w-[85%] rounded-2xl px-4 py-2.5 text-sm whitespace-pre-wrap ${
                    caller ? 'rounded-tl-sm bg-slate-100 text-slate-900' : 'rounded-tr-sm bg-brand-50 text-brand-900'
                  }`}
                >
                  {turn.text}
                </p>
              </li>
            )
          })}
        </ol>
      )}
    </Card>
  )
}

function HeaderField({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-xs font-medium tracking-wide text-slate-500 uppercase">{label}:</dt>
      <dd className="mt-1 font-medium text-slate-900">{value}</dd>
    </div>
  )
}

function Field({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex gap-2">
      <dt className="shrink-0 text-slate-500">{label}:</dt>
      <dd className="text-slate-900">{value}</dd>
    </div>
  )
}

function capitalise(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1)
}
