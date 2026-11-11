import { useId, type ReactNode } from 'react'

/** A content card. With a title it is a labelled region, so tests and screen readers find it by name. */
export function Card({
  title,
  actions,
  children,
  className = '',
  padded = true,
}: {
  title?: string
  actions?: ReactNode
  children: ReactNode
  className?: string
  padded?: boolean
}) {
  const id = useId()
  return (
    <section
      aria-labelledby={title ? id : undefined}
      className={`rounded-xl border border-slate-200 bg-white shadow-[0_1px_2px_rgba(15,23,42,0.04)] ${className}`}
    >
      {(title || actions) && (
        <div className="flex items-center justify-between gap-3 border-b border-slate-100 px-5 py-3.5">
          {title && (
            <h2 id={id} className="text-sm font-semibold text-slate-900">
              {title}
            </h2>
          )}
          {actions}
        </div>
      )}
      <div className={padded ? 'p-5' : ''}>{children}</div>
    </section>
  )
}
