import type { SafetyLevel } from '../format.ts'

/**
 * The safety indicator: always a text label, never colour alone (dashboard-web spec). The icon is decorative and
 * hidden from screen readers; the words carry the meaning.
 */
export function SafetyBadge({ level }: { level: SafetyLevel }) {
  if (!level) {
    return null
  }

  const escalated = level === 'escalated'
  return (
    <span
      className={
        escalated
          ? 'inline-flex items-center gap-1 rounded bg-red-100 px-2 py-0.5 text-xs font-semibold text-red-800'
          : 'inline-flex items-center gap-1 rounded bg-amber-100 px-2 py-0.5 text-xs font-semibold text-amber-900'
      }
    >
      <span aria-hidden="true">⚠</span>
      {escalated ? 'Safety escalation' : 'Safety review'}
    </span>
  )
}
