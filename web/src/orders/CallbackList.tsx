import { useState } from 'react'
import { Link } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CallbackTask } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { PhoneLink } from './PhoneLink.tsx'

/**
 * The callers to call back (kitchen-callbacks): open tasks first with Call and Done, a new one highlighted; the done
 * ones folded below. Done names the version it saw, so two screens cannot both mark it.
 */
export function CallbackList({
  tasks,
  now,
  isNew,
  onChanged,
}: {
  tasks: CallbackTask[]
  now: number
  isNew: (task: CallbackTask) => boolean
  onChanged: (task: CallbackTask) => void
}) {
  const api = useApi()
  const [busy, setBusy] = useState<string | null>(null)
  const [notices, setNotices] = useState<Record<string, string>>({})
  const open = tasks.filter((t) => t.status === 'open')
  const done = tasks.filter((t) => t.status === 'done')
  if (tasks.length === 0) {
    return null
  }

  async function markDone(task: CallbackTask) {
    setBusy(task.id)
    try {
      onChanged(await api.callbacks.done(task.id, task.version))
    } catch (error: unknown) {
      if (error instanceof UnauthorizedError) {
        return
      }
      const current = error instanceof ApiError ? (error.problem as { current?: CallbackTask } | null)?.current : undefined
      if (current) {
        onChanged(current)
        setNotices((n) => ({ ...n, [task.id]: 'Already done on another screen.' }))
      } else {
        setNotices((n) => ({ ...n, [task.id]: 'Could not mark it done. Try again.' }))
      }
    } finally {
      setBusy(null)
    }
  }

  return (
    <section aria-label="Call back" className="space-y-3">
      <h2 className="flex items-center gap-2 text-sm font-semibold tracking-wide text-slate-600 uppercase">
        Call back
        <span className={`rounded-full px-2 text-xs ${open.length > 0 ? 'bg-urgent-bg text-urgent-fg' : 'bg-slate-200 text-slate-700'}`}>{open.length}</span>
      </h2>
      {open.length === 0 && <p className="rounded-xl border border-dashed border-slate-300 p-4 text-sm text-slate-500">Nobody to call back.</p>}
      <ul className="grid gap-3 lg:grid-cols-2">
        {open.map((task) => {
          const ago = Math.max(0, Math.floor((now - Date.parse(task.createdAtUtc)) / 60_000))
          return (
            <li
              key={task.id}
              aria-label={`${task.label}: ${task.customerName ?? 'caller'}`}
              className={`rounded-xl border bg-white p-4 shadow-sm ${isNew(task) ? 'border-brand-600 ring-2 ring-brand-600/30' : 'border-urgent-border'}`}
            >
              <p className="font-semibold text-slate-900">
                {task.label}
                {isNew(task) && <span className="ml-2 rounded-full bg-brand-600 px-2 py-0.5 align-middle text-xs font-semibold text-white">New</span>}
              </p>
              <p className="mt-1 text-sm text-slate-700">
                {task.customerName ?? 'Name not given'}
                {task.orderNumber && ` · order ${task.orderNumber}`} · {ago === 0 ? 'just now' : `${ago} min ago`}
              </p>
              {task.note && <p className="mt-1 text-sm text-slate-600">{task.note}</p>}
              <div className="mt-3 flex flex-wrap items-center gap-2">
                <PhoneLink phone={task.phone} who={task.customerName} />
                <Button variant="primary" aria-label={`Done: ${task.label}, ${task.customerName ?? 'caller'}`} disabled={busy === task.id} onClick={() => void markDone(task)}>
                  Done
                </Button>
                <Link to={`/conversations/${encodeURIComponent(task.conversationId)}`} className="text-sm font-medium text-brand-700 underline">
                  Open the call
                </Link>
              </div>
              {notices[task.id] && (
                <p role="status" className="mt-2 text-sm text-urgent-fg">
                  {notices[task.id]}
                </p>
              )}
            </li>
          )
        })}
      </ul>
      {done.length > 0 && (
        <details className="rounded-lg border border-slate-200 bg-white px-4 py-2 text-sm">
          <summary className="cursor-pointer font-medium text-slate-700">Called back today ({done.length})</summary>
          <ul className="mt-2 space-y-1 text-slate-600">
            {done.map((task) => (
              <li key={task.id}>
                {task.label}: {task.customerName ?? 'caller'}
                {notices[task.id] && <span className="ml-2 text-urgent-fg">{notices[task.id]}</span>}
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  )
}
