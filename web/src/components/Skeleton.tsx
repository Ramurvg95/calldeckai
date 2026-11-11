/**
 * A loading placeholder. It is announced as a status with its label (for screen readers and tests), while the grey
 * bars show the layout to come.
 */
export function Skeleton({ label, lines = 3 }: { label: string; lines?: number }) {
  return (
    <div role="status" className="space-y-3 py-2">
      <span className="sr-only">{label}</span>
      {Array.from({ length: lines }, (_, i) => (
        <div key={i} aria-hidden="true" className="h-4 animate-pulse rounded bg-slate-200" style={{ width: `${90 - i * 15}%` }} />
      ))}
    </div>
  )
}
