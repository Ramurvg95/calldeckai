import { useEffect, useState } from 'react'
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
  ServiceSummary,
  TranscriptTurn,
} from '../api/types.ts'
import { useBusiness } from '../business/context.ts'
import { SafetyBadge } from '../components/SafetyBadge.tsx'
import {
  formatDuration,
  formatLocalDateTime,
  formatOffset,
  outcomeLabel,
  safetyLevel,
  tradeLabel,
  urgencyLabel,
  words,
} from '../format.ts'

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
      <Link to="/" className="text-sm text-slate-600 underline">
        ← All calls
      </Link>

      {state.status === 'loading' && (
        <p role="status" className="text-slate-600">
          Loading call…
        </p>
      )}

      {state.status === 'not-found' && (
        <p className="rounded border border-slate-200 bg-white p-6 text-slate-700">This call was not found.</p>
      )}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded border border-red-200 bg-red-50 p-4">
          <p className="text-red-800">This call could not be loaded.</p>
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

      {state.status === 'ready' && <CallDetail call={state.call} timeZone={timeZone} />}
    </section>
  )
}

function CallDetail({ call, timeZone }: { call: ConversationDetail; timeZone: string | null }) {
  const level = safetyLevel(call)

  return (
    <>
      <header className="space-y-2">
        <h2 className="text-xl font-semibold">Call on {formatLocalDateTime(call.startedAtUtc, timeZone)}</h2>
        <dl className="flex flex-wrap gap-x-6 gap-y-1 text-sm text-slate-700">
          <Field label="Caller" value={call.callerNumber ?? 'Unknown'} />
          <Field label="Duration" value={formatDuration(call.durationSeconds)} />
          <Field label="Outcome" value={outcomeLabel(call.outcome)} />
        </dl>
        <SafetyBadge level={level} />
        {call.latency && <CallTiming latency={call.latency} />}
      </header>

      {level === 'escalated' && (
        <p className="rounded border border-red-300 bg-red-50 p-3 text-red-900">
          This call was escalated for safety
          {call.summary?.escalatedRuleId ? ` (${words(call.summary.escalatedRuleId)})` : ''}. The caller was given the safety
          instructions and the call ended. Follow up with the caller.
        </p>
      )}
      {level === 'review' && (
        <p className="rounded border border-amber-300 bg-amber-50 p-3 text-amber-950">
          Flagged for safety review: a possible danger was mentioned in the call but not escalated during it. Please review
          the transcript and follow up.
        </p>
      )}

      {call.transfer && <Transfer transfer={call.transfer} timeZone={timeZone} />}
      {call.notifications.some((n) => !isText(n)) && (
        <Notifications notifications={call.notifications.filter((n) => !isText(n))} timeZone={timeZone} />
      )}
      {call.notifications.some(isText) && <CallerTexts texts={call.notifications.filter(isText)} timeZone={timeZone} />}
      {call.summary && <Summary summary={call.summary} />}
      {call.appointment && <Appointment appointment={call.appointment} />}
      {call.lead && <Lead lead={call.lead} />}
      <Transcript turns={call.transcript} truncated={call.transcriptTruncated} />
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
}

function isText(n: ConversationNotification): boolean {
  return n.kind === 'booking_confirmation' || n.kind === 'callback_confirmation'
}

const textReasons: Record<string, string> = {
  no_consent: 'the caller did not ask for one',
  opted_out: 'the caller has opted out of texts',
  no_number: 'no number that can receive texts',
  no_sender: 'text sending is not set up',
}

/** Confirmation texts to the caller (caller-confirmations spec): sent, not wanted, or failed. */
function CallerTexts({ texts, timeZone }: { texts: ConversationNotification[]; timeZone: string | null }) {
  return (
    <section aria-labelledby="texts-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="texts-heading" className="mb-2 font-semibold">
        Texts to the caller
      </h3>
      <ul className="space-y-1 text-sm">
        {texts.map((n) => (
          <li key={n.kind} className={n.status === 'failed' ? 'text-red-800' : 'text-slate-800'}>
            {alertNames[n.kind]}: {textStatus(n, timeZone)}
          </li>
        ))}
      </ul>
    </section>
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
    <section aria-labelledby="transfer-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="transfer-heading" className="mb-2 font-semibold">
        Asked for a person
      </h3>
      <p className={followUp ? 'text-sm text-red-800' : 'text-sm text-slate-800'}>{text}</p>
    </section>
  )
}

/** The email alerts sent to the business for this call, or why they were not (design N5). */
function Notifications({ notifications, timeZone }: { notifications: ConversationNotification[]; timeZone: string | null }) {
  return (
    <section aria-labelledby="notifications-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="notifications-heading" className="mb-2 font-semibold">
        Email alerts
      </h3>
      <ul className="space-y-1 text-sm">
        {notifications.map((n) => (
          <li key={n.kind} className={n.status === 'sent' ? 'text-slate-800' : 'text-red-800'}>
            {alertNames[n.kind]}: {notificationText(n, timeZone)}
          </li>
        ))}
      </ul>
    </section>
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
    <p className="text-sm text-slate-600">
      Call timing: average reply {seconds(latency.turnAverageMs)}, slowest {seconds(latency.turnMaxMs)} over {latency.turns}{' '}
      {latency.turns === 1 ? 'reply' : 'replies'} (speech recognition {seconds(latency.transcriberAverageMs)}, end of speech{' '}
      {seconds(latency.endpointingAverageMs)}, AI model {seconds(latency.modelAverageMs)}, voice {seconds(latency.voiceAverageMs)})
    </p>
  )
}

function Summary({ summary }: { summary: ServiceSummary }) {
  return (
    <section aria-labelledby="summary-heading" className="rounded border border-slate-200 bg-white p-4">
      <div className="mb-2 flex flex-wrap items-center gap-2">
        <h3 id="summary-heading" className="font-semibold">
          Intake summary
        </h3>
        <span className="rounded bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-700">Customer-reported</span>
      </div>
      <p className="mb-3 text-sm text-slate-600">What the caller said. Not a diagnosis.</p>
      <p className="mb-3">{summary.technicianSummary}</p>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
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
        <p className="mt-3 text-sm text-slate-600">Not answered: {summary.unansweredOptional.map(words).join(', ')}</p>
      )}
    </section>
  )
}

function Appointment({ appointment }: { appointment: LinkedAppointment }) {
  return (
    <section aria-labelledby="appointment-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="appointment-heading" className="mb-2 font-semibold">
        Appointment booked
      </h3>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
        <Field label="When" value={appointment.spoken} />
        <Field label="Status" value={capitalise(appointment.status)} />
        <Field label="Name" value={appointment.customerName} />
        <Field label="Phone" value={appointment.customerPhone} />
        <Field label="Address" value={appointment.serviceAddress} />
      </dl>
    </section>
  )
}

function Lead({ lead }: { lead: LinkedLead }) {
  return (
    <section aria-labelledby="lead-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="lead-heading" className="mb-2 font-semibold">
        Callback requested
      </h3>
      <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
        <Field label="Name" value={lead.name ?? 'Not given'} />
        <Field label="Phone" value={lead.phone ?? 'Not given'} />
        <Field label="Urgency" value={urgencyLabel(lead.urgency)} />
        <Field label="Address" value={lead.serviceAddress ?? 'Not given'} />
        {lead.description && <Field label="Notes" value={lead.description} />}
      </dl>
    </section>
  )
}

function Transcript({ turns, truncated }: { turns: TranscriptTurn[]; truncated: boolean }) {
  return (
    <section aria-labelledby="transcript-heading" className="rounded border border-slate-200 bg-white p-4">
      <h3 id="transcript-heading" className="mb-2 font-semibold">
        Transcript
      </h3>
      {truncated && (
        <p className="mb-3 text-sm text-slate-600">This call was very long: only its most recent part was stored.</p>
      )}
      {turns.length === 0 ? (
        <p className="text-sm text-slate-600">No transcript was stored for this call.</p>
      ) : (
        <ol className="space-y-2">
          {turns.map((turn, index) => (
            <li key={index} className={turn.speaker === 'caller' ? 'pl-0' : 'pl-6'}>
              <span className="mr-2 text-xs text-slate-500">{formatOffset(turn.offsetSeconds)}</span>
              <span className="mr-1 font-medium">{turn.speaker === 'caller' ? 'Caller' : 'Assistant'}:</span>
              <span className="whitespace-pre-wrap">{turn.text}</span>
            </li>
          ))}
        </ol>
      )}
    </section>
  )
}

function Field({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex gap-1">
      <dt className="text-slate-500">{label}:</dt>
      <dd>{value}</dd>
    </div>
  )
}

function capitalise(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1)
}
