import type { ConversationListItem, Outcome, Urgency } from './api/types.ts'

/** A UTC instant shown in the business's time zone, for example "Nov 30, 2026, 9:00 AM". */
export function formatLocalDateTime(utc: string, timeZone: string | null): string {
  return new Intl.DateTimeFormat('en-US', {
    dateStyle: 'medium',
    timeStyle: 'short',
    ...(timeZone ? { timeZone } : {}),
  }).format(new Date(utc))
}

/** For example "3m 04s", "45s", or "—" when the call has not ended yet. */
export function formatDuration(seconds: number | null): string {
  if (seconds === null) {
    return '—'
  }
  const whole = Math.round(seconds)
  const minutes = Math.floor(whole / 60)
  const rest = whole % 60
  return minutes > 0 ? `${minutes}m ${String(rest).padStart(2, '0')}s` : `${rest}s`
}

const outcomes: Record<Outcome, string> = {
  safety_escalated: 'Safety escalation',
  booked: 'Booked',
  order_placed: 'Order placed',
  lead_captured: 'Callback requested',
  info_only: 'Info only',
  abandoned: 'Abandoned',
}

export function outcomeLabel(outcome: Outcome | null): string {
  return outcome ? outcomes[outcome] : 'In progress'
}

const urgencies: Record<Urgency, string> = { urgent: 'Urgent', soon: 'Soon', routine: 'Routine' }

export function urgencyLabel(urgency: Urgency | null): string {
  return urgency ? urgencies[urgency] : '—'
}

/** "hvac" → "HVAC", "plumbing" → "Plumbing". */
export function tradeLabel(trade: string | null): string {
  if (!trade) {
    return '—'
  }
  return trade === 'hvac' ? 'HVAC' : trade.charAt(0).toUpperCase() + trade.slice(1).replaceAll('-', ' ')
}

export type SafetyLevel = 'escalated' | 'review' | null

/**
 * Escalated during the call (outcome or life_safety flag) outranks a post-call review flag (dashboard-web spec:
 * both are visually distinct from other calls).
 */
export function safetyLevel(call: Pick<ConversationListItem, 'outcome' | 'safetyFlags'>): SafetyLevel {
  if (call.outcome === 'safety_escalated' || call.safetyFlags.includes('life_safety')) {
    return 'escalated'
  }
  return call.safetyFlags.includes('safety_review') ? 'review' : null
}

/** A time into the call, for example "1:05". */
export function formatOffset(seconds: number): string {
  const whole = Math.max(0, Math.floor(seconds))
  return `${Math.floor(whole / 60)}:${String(whole % 60).padStart(2, '0')}`
}

/** An id in words: "water_electrical_contact" → "water electrical contact". */
export function words(id: string): string {
  return id.replaceAll('_', ' ')
}

const dollars = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' })

/** Whole cents as dollars: 6116 is "$61.16". */
export function formatMoney(cents: number): string {
  return dollars.format(cents / 100)
}

/** The clock time of a local time with its offset, as written, for example "2026-11-10T18:20:00-06:00" is "6:20 PM". */
export function formatLocalClock(local: string): string {
  const match = /T(\d{2}):(\d{2})/.exec(local)
  if (!match) {
    return local
  }
  const hours = Number(match[1])
  return `${hours % 12 === 0 ? 12 : hours % 12}:${match[2]} ${hours < 12 ? 'AM' : 'PM'}`
}

/** A North American number as people read it: +13125550177 is (312) 555-0177; others as stored. */
export function formatPhone(e164: string): string {
  const match = /^\+1(\d{3})(\d{3})(\d{4})$/.exec(e164)
  return match ? `(${match[1]}) ${match[2]}-${match[3]}` : e164
}
