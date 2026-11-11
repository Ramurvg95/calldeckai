import type { ReactNode } from 'react'
import { Icon, type IconName } from './Icon.tsx'

/** What a page shows instead of an empty table or chart (spec "The overview has a useful empty state"). */
export function EmptyState({ icon = 'phone', title, children }: { icon?: IconName; title: string; children?: ReactNode }) {
  return (
    <div className="flex flex-col items-center px-6 py-12 text-center">
      <span className="mb-4 flex h-12 w-12 items-center justify-center rounded-full bg-brand-50 text-brand-600">
        <Icon name={icon} className="h-6 w-6" />
      </span>
      <p className="text-base font-semibold text-slate-900">{title}</p>
      {children && <div className="mt-1 max-w-md text-sm text-slate-600">{children}</div>}
    </div>
  )
}
