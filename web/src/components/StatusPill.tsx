import type { Outcome, Urgency } from '../api/types.ts'
import { outcomeLabel, urgencyLabel, type SafetyLevel } from '../format.ts'
import { Icon, type IconName } from './Icon.tsx'

export type Tone = 'safety' | 'urgent' | 'success' | 'neutral' | 'info'

const toneClasses: Record<Tone, string> = {
  safety: 'bg-safety-bg text-safety-fg ring-safety-border',
  urgent: 'bg-urgent-bg text-urgent-fg ring-urgent-border',
  success: 'bg-success-bg text-success-fg ring-success-border',
  neutral: 'bg-neutral-bg text-neutral-fg ring-neutral-border',
  info: 'bg-info-bg text-info-fg ring-info-border',
}

/**
 * A labelled status: always words, never colour alone (spec "Status is shown the same way everywhere"). The icon is
 * decorative.
 */
export function StatusPill({ tone, label, icon }: { tone: Tone; label: string; icon?: IconName }) {
  return (
    <span
      className={`inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-xs font-medium whitespace-nowrap ring-1 ring-inset ${toneClasses[tone]}`}
    >
      {icon && <Icon name={icon} className="h-3.5 w-3.5" />}
      {label}
    </span>
  )
}

const outcomeTones: Record<Outcome, Tone> = {
  safety_escalated: 'safety',
  booked: 'success',
  order_placed: 'success',
  lead_captured: 'info',
  info_only: 'neutral',
  abandoned: 'neutral',
}

export function OutcomePill({ outcome }: { outcome: Outcome | null }) {
  return <StatusPill tone={outcome ? outcomeTones[outcome] : 'neutral'} label={outcomeLabel(outcome)} />
}

export function UrgencyPill({ urgency }: { urgency: Urgency | null }) {
  if (!urgency) {
    return null
  }
  return <StatusPill tone={urgency === 'urgent' ? 'urgent' : 'neutral'} label={urgencyLabel(urgency)} />
}

/** Escalated during the call outranks a post-call review flag (dashboard-web spec). Nothing for other calls. */
export function SafetyPill({ level }: { level: SafetyLevel }) {
  if (!level) {
    return null
  }
  return level === 'escalated' ? (
    <StatusPill tone="safety" icon="alert" label="Safety escalation" />
  ) : (
    <StatusPill tone="urgent" icon="alert" label="Safety review" />
  )
}
