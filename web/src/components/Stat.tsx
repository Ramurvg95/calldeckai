import { Icon, type IconName } from './Icon.tsx'

/** One headline number with its label (the overview's figures). */
export function Stat({ label, value, hint, icon, tone = 'brand' }: { label: string; value: string; hint?: string; icon: IconName; tone?: 'brand' | 'safety' | 'urgent' | 'success' }) {
  const iconColours = {
    brand: 'bg-brand-50 text-brand-600',
    safety: 'bg-safety-bg text-safety-fg',
    urgent: 'bg-urgent-bg text-urgent-fg',
    success: 'bg-success-bg text-success-fg',
  }[tone]
  return (
    <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-[0_1px_2px_rgba(15,23,42,0.04)]">
      <div className="flex items-center justify-between gap-3">
        <dt className="text-sm font-medium text-slate-600">{label}</dt>
        <span className={`flex h-8 w-8 items-center justify-center rounded-lg ${iconColours}`}>
          <Icon name={icon} className="h-4 w-4" />
        </span>
      </div>
      <dd className="mt-2 text-3xl font-semibold tracking-tight text-slate-900 tabular-nums">{value}</dd>
      {hint && <p className="mt-1 text-xs text-slate-500">{hint}</p>}
    </div>
  )
}
