import { useEffect, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CallFilters, ConversationListItem, Outcome, Urgency } from '../api/types.ts'
import { useBusiness } from '../business/context.ts'
import { Button } from '../components/Button.tsx'
import { EmptyState } from '../components/EmptyState.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { OutcomePill, SafetyPill, UrgencyPill } from '../components/StatusPill.tsx'
import { formatDuration, formatLocalDateTime, safetyLevel, tradeLabel } from '../format.ts'

type ListState =
  | { status: 'loading' }
  | { status: 'error' }
  | {
      status: 'ready'
      items: ConversationListItem[]
      nextCursor: string | null
      scanLimitReached: boolean
      loadingMore: boolean
      moreFailed: boolean
    }

const outcomeOptions: { value: Outcome; label: string }[] = [
  { value: 'booked', label: 'Booked' },
  { value: 'order_placed', label: 'Order placed' },
  { value: 'lead_captured', label: 'Callback requested' },
  { value: 'safety_escalated', label: 'Safety escalation' },
  { value: 'info_only', label: 'Info only' },
  { value: 'abandoned', label: 'Abandoned' },
]

const urgencyOptions: { value: Urgency; label: string }[] = [
  { value: 'urgent', label: 'Urgent' },
  { value: 'soon', label: 'Soon' },
  { value: 'routine', label: 'Routine' },
]

/** The filters kept in the address (call-search spec "Filters are kept in the page address"). */
function filtersFrom(params: URLSearchParams): CallFilters {
  const outcome = params.get('outcome')
  const urgency = params.get('urgency')
  return {
    q: params.get('q') ?? undefined,
    outcome: outcomeOptions.some((o) => o.value === outcome) ? (outcome as Outcome) : undefined,
    urgency: urgencyOptions.some((u) => u.value === urgency) ? (urgency as Urgency) : undefined,
    safety: params.get('safety') === 'true' || undefined,
    from: params.get('from') ?? undefined,
    to: params.get('to') ?? undefined,
  }
}

const noFilters = { q: null, outcome: null, urgency: null, safety: null, from: null, to: null }

/**
 * The business's calls, newest first, with search and filters (dashboard-web and call-search specs: list, safety
 * indicator, loading, empty and error states).
 */
export function ConversationsPage() {
  const api = useApi()
  const { timeZone } = useBusiness()
  const [params, setParams] = useSearchParams()
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<ListState>({ status: 'loading' })
  const key = params.toString()
  const filters = filtersFrom(params)
  const filtered = Object.values(filters).some(Boolean)

  useEffect(() => {
    const controller = new AbortController()
    api.listConversations({ filters: filtersFrom(new URLSearchParams(key)) }, { signal: controller.signal }).then(
      (page) =>
        setState({
          status: 'ready',
          items: page.items,
          nextCursor: page.nextCursor,
          scanLimitReached: page.scanLimitReached ?? false,
          loadingMore: false,
          moreFailed: false,
        }),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setState({ status: 'error' })
        }
      },
    )
    return () => controller.abort()
  }, [api, attempt, key])

  function retry() {
    setState({ status: 'loading' })
    setAttempt((n) => n + 1)
  }

  function update(changes: Record<string, string | null>) {
    const next = new URLSearchParams(params)
    for (const [name, value] of Object.entries(changes)) {
      if (value) {
        next.set(name, value)
      } else {
        next.delete(name)
      }
    }
    setState({ status: 'loading' })
    setParams(next, { replace: true })
  }

  async function loadMore() {
    if (state.status !== 'ready' || !state.nextCursor) {
      return
    }
    const current = state
    setState({ ...current, loadingMore: true, moreFailed: false })
    try {
      const page = await api.listConversations({ cursor: current.nextCursor, filters })
      setState({
        ...current,
        items: [...current.items, ...page.items],
        nextCursor: page.nextCursor,
        scanLimitReached: page.scanLimitReached ?? false,
        loadingMore: false,
      })
    } catch (failure) {
      if (!(failure instanceof UnauthorizedError)) {
        setState({ ...current, loadingMore: false, moreFailed: true })
      }
    }
  }

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Calls</h1>
        <p className="mt-1 text-sm text-slate-600">Every call your assistant answered, newest first.</p>
      </header>

      {/* Keyed by the address, so the search box shows the address's text after a reload or "Clear filters". */}
      <FilterBar key={key} filters={filters} filtered={filtered} onChange={update} onClear={() => update(noFilters)} />

      {state.status === 'loading' && <Skeleton label="Loading calls…" lines={5} />}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
          <p className="text-safety-fg">Your calls could not be loaded.</p>
          <Button onClick={retry}>Try again</Button>
        </div>
      )}

      {state.status === 'ready' && state.items.length === 0 && (
        <div className="rounded-xl border border-dashed border-slate-300 bg-white">
          {filtered ? (
            <EmptyState icon="search" title="No calls match these filters.">
              Try a different search, or clear the filters.
            </EmptyState>
          ) : (
            <EmptyState title="No calls yet.">Calls the assistant answers will appear here.</EmptyState>
          )}
        </div>
      )}

      {state.status === 'ready' && state.items.length > 0 && (
        <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-[0_1px_2px_rgba(15,23,42,0.04)]">
          <table className="w-full text-left text-sm">
            <thead className="border-b border-slate-200 bg-slate-50 text-xs font-medium tracking-wide text-slate-500 uppercase">
              <tr>
                <th scope="col" className="px-4 py-3">
                  When
                </th>
                <th scope="col" className="px-4 py-3">
                  Caller
                </th>
                <th scope="col" className="hidden px-4 py-3 md:table-cell">
                  Problem
                </th>
                <th scope="col" className="hidden px-4 py-3 sm:table-cell">
                  Urgency
                </th>
                <th scope="col" className="px-4 py-3">
                  Outcome
                </th>
                <th scope="col" className="hidden px-4 py-3 text-right lg:table-cell">
                  Duration
                </th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {state.items.map((call) => (
                <CallRow key={call.id} call={call} timeZone={timeZone} />
              ))}
            </tbody>
          </table>
        </div>
      )}

      {state.status === 'ready' && (state.nextCursor || state.scanLimitReached) && (
        <div className="flex flex-wrap items-center gap-3">
          {state.scanLimitReached && <p className="text-sm text-slate-600">Only your most recent calls were searched so far.</p>}
          {state.nextCursor && (
            <Button onClick={() => void loadMore()} disabled={state.loadingMore}>
              {state.loadingMore ? 'Loading…' : state.scanLimitReached ? 'Search older calls' : 'Load more'}
            </Button>
          )}
          {state.moreFailed && (
            <span role="alert" className="text-sm text-safety-fg">
              More calls could not be loaded.
            </span>
          )}
        </div>
      )}
    </section>
  )
}

/** One call. Narrow screens keep When, Caller and Outcome; the rest appears as space allows. */
function CallRow({ call, timeZone }: { call: ConversationListItem; timeZone: string | null }) {
  const level = safetyLevel(call)
  const accent =
    level === 'escalated'
      ? 'bg-safety-bg/60 shadow-[inset_3px_0_0_var(--color-safety-fg)]'
      : level === 'review'
        ? 'shadow-[inset_3px_0_0_var(--color-urgent-fg)]'
        : ''
  return (
    <tr className={`transition-colors hover:bg-slate-50 ${accent}`}>
      <td className="px-4 py-3 whitespace-nowrap">
        <Link to={`/conversations/${encodeURIComponent(call.id)}`} className="font-medium text-slate-900 hover:text-brand-700">
          {formatLocalDateTime(call.startedAtUtc, timeZone)}
        </Link>
      </td>
      <td className="px-4 py-3">
        {call.callerName && <span className="block font-medium text-slate-900">{call.callerName}</span>}
        <span className="block font-mono text-xs text-slate-500">{call.callerNumber}</span>
      </td>
      <td className="hidden px-4 py-3 md:table-cell">
        <span className="block text-slate-900">{call.problem ?? '—'}</span>
        <span className="block text-xs text-slate-500">{tradeLabel(call.trade)}</span>
      </td>
      <td className="hidden px-4 py-3 sm:table-cell">{call.urgency ? <UrgencyPill urgency={call.urgency} /> : '—'}</td>
      <td className="px-4 py-3">
        <div className="flex flex-wrap items-center gap-1.5">
          {/* An escalated call's safety pill already says so; don't repeat it as the outcome. */}
          {call.outcome !== 'safety_escalated' && <OutcomePill outcome={call.outcome} />}
          <SafetyPill level={level} />
        </div>
      </td>
      <td className="hidden px-4 py-3 text-right text-slate-600 tabular-nums lg:table-cell">{formatDuration(call.durationSeconds)}</td>
    </tr>
  )
}

/** Search box and filters; a change is written to the address, which reloads the list. */
function FilterBar({
  filters,
  filtered,
  onChange,
  onClear,
}: {
  filters: CallFilters
  filtered: boolean
  onChange: (changes: Record<string, string | null>) => void
  onClear: () => void
}) {
  const [query, setQuery] = useState(filters.q ?? '')

  function search(event: FormEvent) {
    event.preventDefault()
    onChange({ q: query.trim() || null })
  }

  const control = 'rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-700 shadow-sm'
  return (
    <div className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-white p-3 shadow-[0_1px_2px_rgba(15,23,42,0.04)] xl:flex-row xl:items-center">
      <form role="search" onSubmit={search} className="relative flex-1">
        <Icon name="search" className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-slate-400" />
        <input
          type="search"
          aria-label="Search calls"
          placeholder="Search by name, phone digits or problem"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          className="w-full rounded-lg border border-slate-300 py-2 pr-3 pl-9 text-sm shadow-sm"
        />
      </form>
      <div className="flex flex-wrap items-center gap-2">
        <select aria-label="Outcome" value={filters.outcome ?? ''} onChange={(e) => onChange({ outcome: e.target.value || null })} className={control}>
          <option value="">All outcomes</option>
          {outcomeOptions.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
        <select aria-label="Urgency" value={filters.urgency ?? ''} onChange={(e) => onChange({ urgency: e.target.value || null })} className={control}>
          <option value="">Any urgency</option>
          {urgencyOptions.map((u) => (
            <option key={u.value} value={u.value}>
              {u.label}
            </option>
          ))}
        </select>
        <label className="flex items-center gap-1.5 text-sm text-slate-700">
          From
          <input type="date" value={filters.from ?? ''} onChange={(e) => onChange({ from: e.target.value || null })} className={control} />
        </label>
        <label className="flex items-center gap-1.5 text-sm text-slate-700">
          To
          <input type="date" value={filters.to ?? ''} onChange={(e) => onChange({ to: e.target.value || null })} className={control} />
        </label>
        <label className="flex items-center gap-2 px-2 py-2 text-sm text-slate-700">
          <input
            type="checkbox"
            checked={filters.safety ?? false}
            onChange={(e) => onChange({ safety: e.target.checked ? 'true' : null })}
            className="h-4 w-4 accent-brand-600"
          />
          Safety only
        </label>
        {filtered && (
          <Button variant="ghost" onClick={onClear}>
            <Icon name="close" className="h-4 w-4" />
            Clear filters
          </Button>
        )}
      </div>
    </div>
  )
}
