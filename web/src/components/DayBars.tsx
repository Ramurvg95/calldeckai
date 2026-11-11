import { useState } from 'react'

/** "2026-11-10" → a date at noon UTC, so formatting in UTC never shifts the day. */
function day(date: string): Date {
  return new Date(`${date}T12:00:00Z`)
}

const weekday = new Intl.DateTimeFormat('en-US', { weekday: 'short', timeZone: 'UTC' })
const longDay = new Intl.DateTimeFormat('en-US', { weekday: 'long', month: 'long', day: 'numeric', timeZone: 'UTC' })

function callsText(n: number): string {
  return `${n} ${n === 1 ? 'call' : 'calls'}`
}

/**
 * Calls per day as columns (dashboard-redesign design V6, dataviz mark specs): one brand hue, columns at most 24 px
 * wide with a 4 px rounded cap and a square base, only the busiest day labelled, a hover/focus tooltip on every column,
 * and the same numbers in a table for screen readers.
 */
export function DayBars({ days, title }: { days: { date: string; calls: number }[]; title: string }) {
  const [active, setActive] = useState<number | null>(null)
  const max = Math.max(1, ...days.map((d) => d.calls))
  const busiest = days.reduce((best, d, i) => (d.calls > (days[best]?.calls ?? 0) ? i : best), 0)

  return (
    <div>
      <div className="relative flex h-44 items-end gap-2 border-b border-slate-200">
        {days.map((d, i) => (
          <div
            key={d.date}
            tabIndex={0}
            role="img"
            aria-label={`${longDay.format(day(d.date))}: ${callsText(d.calls)}`}
            onPointerEnter={() => setActive(i)}
            onPointerLeave={() => setActive(null)}
            onFocus={() => setActive(i)}
            onBlur={() => setActive(null)}
            className="relative flex h-full flex-1 cursor-default flex-col items-center justify-end rounded-sm outline-offset-2"
          >
            {/* The busiest day's value rides on its cap; the rest live in the tooltip and the table. */}
            {i === busiest && d.calls > 0 && (
              <span aria-hidden="true" className="mb-1 text-xs font-semibold text-slate-700 tabular-nums">
                {d.calls}
              </span>
            )}
            <span
              className={`w-full max-w-6 rounded-t-[4px] transition-colors ${active === i ? 'bg-brand-700' : 'bg-brand-600'}`}
              style={{ height: d.calls === 0 ? '2px' : `${(d.calls / max) * 85}%`, opacity: d.calls === 0 ? 0.25 : 1 }}
            />
            {active === i && (
              <span className="pointer-events-none absolute bottom-full z-10 mb-1 rounded-lg bg-slate-900 px-2.5 py-1.5 text-xs whitespace-nowrap text-white shadow-lg">
                <strong className="font-semibold">{callsText(d.calls)}</strong> · {longDay.format(day(d.date))}
              </span>
            )}
          </div>
        ))}
      </div>
      <div className="mt-2 flex gap-2" aria-hidden="true">
        {days.map((d) => (
          <span key={d.date} className="flex-1 text-center text-xs text-slate-500">
            {weekday.format(day(d.date))}
          </span>
        ))}
      </div>
      <table className="sr-only">
        <caption>{title}</caption>
        <thead>
          <tr>
            <th scope="col">Day</th>
            <th scope="col">Calls</th>
          </tr>
        </thead>
        <tbody>
          {days.map((d) => (
            <tr key={d.date}>
              <td>{longDay.format(day(d.date))}</td>
              <td>{d.calls}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
