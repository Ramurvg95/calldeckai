import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { ConversationListItem } from '../api/types.ts'
import { useBusiness } from '../business/context.ts'
import { SafetyBadge } from '../components/SafetyBadge.tsx'
import { formatDuration, formatLocalDateTime, outcomeLabel, safetyLevel, tradeLabel, urgencyLabel } from '../format.ts'

type ListState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'ready'; items: ConversationListItem[]; nextCursor: string | null; loadingMore: boolean; moreFailed: boolean }

/** The business's calls, newest first (dashboard-web spec: list, safety indicator, loading, empty and error states). */
export function ConversationsPage() {
  const api = useApi()
  const { timeZone } = useBusiness()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<ListState>({ status: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    api.listConversations({}, { signal: controller.signal }).then(
      (page) => setState({ status: 'ready', items: page.items, nextCursor: page.nextCursor, loadingMore: false, moreFailed: false }),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setState({ status: 'error' })
        }
      },
    )
    return () => controller.abort()
  }, [api, attempt])

  function retry() {
    setState({ status: 'loading' })
    setAttempt((n) => n + 1)
  }

  async function loadMore() {
    if (state.status !== 'ready' || !state.nextCursor) {
      return
    }
    const current = state
    setState({ ...current, loadingMore: true, moreFailed: false })
    try {
      const page = await api.listConversations({ cursor: current.nextCursor })
      setState({ ...current, items: [...current.items, ...page.items], nextCursor: page.nextCursor, loadingMore: false })
    } catch (failure) {
      if (!(failure instanceof UnauthorizedError)) {
        setState({ ...current, loadingMore: false, moreFailed: true })
      }
    }
  }

  return (
    <section>
      <h2 className="mb-4 text-xl font-semibold">Calls</h2>

      {state.status === 'loading' && (
        <p role="status" className="text-slate-600">
          Loading calls…
        </p>
      )}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded border border-red-200 bg-red-50 p-4">
          <p className="text-red-800">Your calls could not be loaded.</p>
          <button type="button" onClick={retry} className="rounded border border-slate-300 bg-white px-3 py-1">
            Try again
          </button>
        </div>
      )}

      {state.status === 'ready' && state.items.length === 0 && (
        <p className="rounded border border-dashed border-slate-300 bg-white p-6 text-center text-slate-600">
          No calls yet. Calls the assistant answers will appear here.
        </p>
      )}

      {state.status === 'ready' && state.items.length > 0 && (
        <>
          <div className="overflow-x-auto rounded border border-slate-200 bg-white">
            <table className="w-full text-left text-sm">
              <thead className="border-b border-slate-200 bg-slate-50 text-slate-600">
                <tr>
                  <th scope="col" className="px-3 py-2 font-medium">Started</th>
                  <th scope="col" className="px-3 py-2 font-medium">Caller</th>
                  <th scope="col" className="px-3 py-2 font-medium">Duration</th>
                  <th scope="col" className="px-3 py-2 font-medium">Trade</th>
                  <th scope="col" className="px-3 py-2 font-medium">Urgency</th>
                  <th scope="col" className="px-3 py-2 font-medium">Outcome</th>
                </tr>
              </thead>
              <tbody>
                {state.items.map((call) => {
                  const level = safetyLevel(call)
                  return (
                    <tr
                      key={call.id}
                      className={
                        level === 'escalated'
                          ? 'border-b border-l-4 border-slate-100 border-l-red-600 bg-red-50/40'
                          : level === 'review'
                            ? 'border-b border-l-4 border-slate-100 border-l-amber-500'
                            : 'border-b border-slate-100'
                      }
                    >
                      <td className="px-3 py-2">
                        <Link to={`/conversations/${encodeURIComponent(call.id)}`} className="text-slate-900 underline">
                          {formatLocalDateTime(call.startedAtUtc, timeZone)}
                        </Link>
                      </td>
                      <td className="px-3 py-2 font-mono">{call.callerNumber}</td>
                      <td className="px-3 py-2">{formatDuration(call.durationSeconds)}</td>
                      <td className="px-3 py-2">{tradeLabel(call.trade)}</td>
                      <td className="px-3 py-2">{urgencyLabel(call.urgency)}</td>
                      <td className="px-3 py-2">
                        <div className="flex flex-wrap items-center gap-2">
                          {/* An escalated call's badge already says so; don't repeat it as the outcome text. */}
                          {call.outcome !== 'safety_escalated' && <span>{outcomeLabel(call.outcome)}</span>}
                          <SafetyBadge level={level} />
                        </div>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          {state.nextCursor && (
            <div className="mt-4 flex items-center gap-3">
              <button
                type="button"
                onClick={() => void loadMore()}
                disabled={state.loadingMore}
                className="rounded border border-slate-300 bg-white px-3 py-1 disabled:opacity-50"
              >
                {state.loadingMore ? 'Loading…' : 'Load more'}
              </button>
              {state.moreFailed && (
                <span role="alert" className="text-red-800">
                  More calls could not be loaded.
                </span>
              )}
            </div>
          )}
        </>
      )}
    </section>
  )
}
