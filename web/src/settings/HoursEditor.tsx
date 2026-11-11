import type { Weekday } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { dayProblems, defaultInterval, type DayHours, type Interval } from './form.ts'
import { FieldErrors } from './fields.tsx'
import { fieldId, inputClasses } from './ids.ts'

const dayNames: Record<Weekday, string> = {
  monday: 'Monday',
  tuesday: 'Tuesday',
  wednesday: 'Wednesday',
  thursday: 'Thursday',
  friday: 'Friday',
  saturday: 'Saturday',
  sunday: 'Sunday',
}

const workdays: Weekday[] = ['tuesday', 'wednesday', 'thursday', 'friday']

/**
 * A week of opening intervals (business-settings design S5): each day closed or one or more intervals. `errors` are
 * the server's messages by day and interval index.
 */
export function HoursEditor({
  name,
  days,
  onChange,
  errors,
}: {
  /** "hours" or "transferHours": the field name, used for ids. */
  name: string
  days: DayHours[]
  onChange: (days: DayHours[]) => void
  errors: Map<string, string[]>
}) {
  function setDay(day: Weekday, intervals: Interval[]) {
    onChange(days.map((d) => (d.day === day ? { day, intervals } : d)))
  }

  const monday = days.find((d) => d.day === 'monday')!

  return (
    <div className="space-y-3">
      <div className="flex justify-end">
        <Button onClick={() => onChange(days.map((d) => (workdays.includes(d.day) ? { day: d.day, intervals: monday.intervals.map((i) => ({ ...i })) } : d)))}>
          Copy Monday to weekdays
        </Button>
      </div>
      <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200">
        {days.map((d) => (
          <DayRow key={d.day} name={name} day={d} onChange={(intervals) => setDay(d.day, intervals)} errors={errors} />
        ))}
      </ul>
    </div>
  )
}

function DayRow({
  name,
  day,
  onChange,
  errors,
}: {
  name: string
  day: DayHours
  onChange: (intervals: Interval[]) => void
  errors: Map<string, string[]>
}) {
  const label = dayNames[day.day]
  const open = day.intervals.length > 0
  const problems = dayProblems(day)
  const openId = fieldId(`${name}-${day.day}-open`)

  function setInterval(index: number, interval: Interval) {
    onChange(day.intervals.map((existing, i) => (i === index ? interval : existing)))
  }

  return (
    <li role="group" aria-label={label} className="flex flex-col gap-3 px-4 py-3 sm:flex-row sm:items-start">
      <div className="flex w-36 shrink-0 items-center gap-2 pt-2">
        <input
          id={openId}
          type="checkbox"
          checked={open}
          onChange={(e) => onChange(e.target.checked ? [{ ...defaultInterval }] : [])}
          aria-label={`Open on ${label}`}
          className="h-4 w-4 rounded border-slate-300 text-brand-600 focus:ring-brand-600"
        />
        <span className="text-sm font-medium text-slate-800">{label}</span>
      </div>

      <div className="min-w-0 flex-1 space-y-2">
        {!open && <p className="pt-2 text-sm text-slate-500">Closed</p>}
        {day.intervals.map((interval, i) => {
          const suffix = i === 0 ? '' : ` (${i + 1})`
          const id = fieldId(`${name}-${day.day}-${i}`)
          const messages = [...(problems.intervals.has(i) ? [problems.intervals.get(i)!] : []), ...(errors.get(`${day.day}:${i}`) ?? [])]
          const invalid = messages.length > 0
          return (
            <div key={i}>
              <div className="flex flex-wrap items-center gap-2">
                <input
                  id={`${id}-opens`}
                  type="time"
                  value={interval.opens}
                  onChange={(e) => setInterval(i, { ...interval, opens: e.target.value })}
                  aria-label={`${label} opens${suffix}`}
                  aria-invalid={invalid || undefined}
                  aria-describedby={invalid ? `${id}-errors` : undefined}
                  className={`${inputClasses(invalid)} w-32`}
                />
                <span className="text-sm text-slate-500">to</span>
                <input
                  type="time"
                  value={interval.closes}
                  onChange={(e) => setInterval(i, { ...interval, closes: e.target.value })}
                  aria-label={`${label} closes${suffix}`}
                  aria-invalid={invalid || undefined}
                  aria-describedby={invalid ? `${id}-errors` : undefined}
                  className={`${inputClasses(invalid)} w-32`}
                />
                {day.intervals.length > 1 && (
                  <Button variant="ghost" onClick={() => onChange(day.intervals.filter((_, j) => j !== i))} aria-label={`Remove ${label} hours${suffix || ' (1)'}`}>
                    Remove
                  </Button>
                )}
              </div>
              <FieldErrors id={`${id}-errors`} messages={messages} />
            </div>
          )
        })}
        {problems.overlap && <p className="text-sm text-safety-fg">These hours overlap.</p>}
        {(errors.get(day.day) ?? []).map((message) => (
          <p key={message} className="text-sm text-safety-fg">
            {message}
          </p>
        ))}
        {open && (
          <Button
            variant="ghost"
            onClick={() => {
              const last = day.intervals.at(-1)!
              onChange([...day.intervals, { opens: last.closes, closes: last.closes < '20:00' ? '20:00' : '23:59' }])
            }}
            aria-label={`Add hours on ${label}`}
          >
            Add hours
          </Button>
        )}
      </div>
    </li>
  )
}
