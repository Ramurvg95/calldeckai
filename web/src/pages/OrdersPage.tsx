import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { Link } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CancelReason, KitchenOrder, OrderStatus } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { formatLocalClock, formatMoney } from '../format.ts'
import { createChime, playChime, rememberSound, soundWasOn } from '../orders/chime.ts'
import { CallbackList } from '../orders/CallbackList.tsx'
import { PhoneLink } from '../orders/PhoneLink.tsx'
import { newForMs, useOrderBoard } from '../orders/useOrderBoard.ts'

const columns: { status: OrderStatus; title: string }[] = [
  { status: 'placed', title: 'New' },
  { status: 'accepted', title: 'Accepted' },
  { status: 'ready', title: 'Ready' },
]

const nextStep: Partial<Record<OrderStatus, { to: OrderStatus; label: string }>> = {
  placed: { to: 'accepted', label: 'Accept' },
  accepted: { to: 'ready', label: 'Mark ready' },
  ready: { to: 'picked_up', label: 'Picked up' },
}

const reasons: { value: CancelReason; label: string }[] = [
  { value: 'caller_cancelled', label: 'Caller cancelled' },
  { value: 'item_unavailable', label: 'Item unavailable' },
  { value: 'other', label: 'Other' },
]

const statusNames: Record<OrderStatus, string> = { placed: 'New', accepted: 'Accepted', ready: 'Ready', picked_up: 'Picked up', cancelled: 'Cancelled' }

/** Minutes between two instants, rounded down. */
function minutes(fromMs: number, toMs: number): number {
  return Math.floor((toMs - fromMs) / 60_000)
}

/**
 * The kitchen's orders (kitchen-orders design K5–K7): today's orders in three columns, moved on with large buttons,
 * checked every 10 seconds; a new order is highlighted, with an optional sound. Made to be left open on a tablet.
 */
export function OrdersPage() {
  const api = useApi()
  const chime = useRef<AudioContext | null>(null)
  const [soundOn, setSoundOn] = useState(false)
  const [now, setNow] = useState(() => Date.now())
  const [notices, setNotices] = useState<Record<string, string>>({})

  // Sound needs a tap before browsers allow it: a remembered "on" still waits for this page's first tap.
  const [rememberedOn] = useState(soundWasOn)

  const onNew = useCallback(() => {
    if (chime.current) {
      playChime(chime.current)
    }
  }, [])
  const { state, firstSeen, refresh, replace, replaceCallback } = useOrderBoard(onNew)

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 15_000)
    return () => clearInterval(timer)
  }, [])

  function toggleSound() {
    if (soundOn) {
      setSoundOn(false)
      rememberSound(false)
      return
    }
    chime.current ??= createChime()
    if (chime.current) {
      playChime(chime.current) // also proves the sound works
    }
    setSoundOn(true)
    rememberSound(true)
  }

  const change = useCallback(
    async (order: KitchenOrder, to: OrderStatus, reason?: CancelReason) => {
      setNotices((current) => ({ ...current, [order.id]: '' }))
      try {
        replace(await api.orders.changeStatus(order.id, to, order.version, reason))
      } catch (error: unknown) {
        if (error instanceof UnauthorizedError) {
          return
        }
        if (error instanceof ApiError && error.status === 409) {
          const current = (error.problem as { current?: KitchenOrder } | null)?.current
          if (current) {
            replace(current)
          }
          setNotices((n) => ({ ...n, [order.id]: 'Updated on another screen.' }))
        } else if (error instanceof ApiError && error.status === 400) {
          setNotices((n) => ({ ...n, [order.id]: (error.problem as { title?: string } | null)?.title ?? 'That change is not possible.' }))
        } else {
          setNotices((n) => ({ ...n, [order.id]: 'Could not save. Check the connection and try again.' }))
        }
      }
      void refresh() // the summary and the other screens' changes
    },
    [api, replace, refresh],
  )

  return (
    <section className="space-y-6">
      <header className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight">Orders</h1>
          <p className="mt-1 text-sm text-slate-600">Today&apos;s phone orders. New orders appear here within about 10 seconds.</p>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          {rememberedOn && !soundOn && <span className="text-xs text-slate-500">Tap to turn the sound back on.</span>}
          <Button aria-pressed={soundOn} onClick={toggleSound}>
            <Icon name="alert" className="h-4 w-4" />
            {soundOn ? 'Sound on' : 'Sound off'}
          </Button>
        </div>
      </header>

      {state.status === 'loading' && <Skeleton label="Loading orders" lines={4} />}
      {state.status === 'error' && (
        <div role="alert" className="rounded-xl border border-safety-border bg-safety-bg p-5 text-sm text-safety-fg">
          <p>The orders could not be loaded.</p>
          <Button className="mt-3" onClick={() => void refresh()}>
            Try again
          </Button>
        </div>
      )}
      {state.status === 'not-restaurant' && <p className="text-sm text-slate-600">Orders are for restaurants.</p>}

      {state.status === 'ready' && (
        <>
          {state.stale && (
            <p role="status" className="rounded-lg border border-urgent-border bg-urgent-bg px-4 py-2 text-sm text-urgent-fg">
              Could not check for new orders. Still trying…
            </p>
          )}
          <CallbackList
            tasks={state.callbacks}
            now={now}
            isNew={(task) => (firstSeen[`cb:${task.id}`] ?? 0) > now - newForMs}
            onChanged={replaceCallback}
          />

          <dl aria-label="Today" className="grid grid-cols-2 gap-4 sm:max-w-md">
            <Figure label="Orders today" value={String(state.board.summary.orders)} />
            <Figure label="Revenue today" value={formatMoney(state.board.summary.revenueCents)} />
          </dl>

          <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
            {columns.map((column) => {
              const orders = state.board.orders.filter((o) => o.status === column.status)
              return (
                <section key={column.status} aria-label={column.title} className="space-y-3">
                  <h2 className="flex items-center gap-2 text-sm font-semibold tracking-wide text-slate-600 uppercase">
                    {column.title}
                    <span className="rounded-full bg-slate-200 px-2 text-xs text-slate-700">{orders.length}</span>
                  </h2>
                  {orders.length === 0 ? (
                    <p className="rounded-xl border border-dashed border-slate-300 p-4 text-sm text-slate-500">None.</p>
                  ) : (
                    orders
                      .slice()
                      .reverse() // oldest first: the next to cook is on top
                      .map((order) => (
                        <OrderCard
                          key={order.id}
                          order={order}
                          now={now}
                          isNew={(firstSeen[order.id] ?? 0) > now - newForMs}
                          notice={notices[order.id]}
                          onChange={change}
                        />
                      ))
                  )}
                </section>
              )
            })}
          </div>

          <DoneToday orders={state.board.orders.filter((o) => o.status === 'picked_up' || o.status === 'cancelled')} />
        </>
      )}
    </section>
  )
}

function Figure({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-xl border border-slate-200 bg-white p-4">
      <dt className="text-xs font-medium tracking-wide text-slate-500 uppercase">{label}</dt>
      <dd className="mt-1 text-2xl font-semibold tabular-nums">{value}</dd>
    </div>
  )
}

function OrderCard({
  order,
  now,
  isNew,
  notice,
  onChange,
}: {
  order: KitchenOrder
  now: number
  isNew: boolean
  notice: string | undefined
  onChange: (order: KitchenOrder, to: OrderStatus, reason?: CancelReason) => Promise<void>
}) {
  const titleId = useId()
  const [asking, setAsking] = useState<'ready' | 'cancel' | null>(null)
  const [reason, setReason] = useState<CancelReason | null>(null)
  const [busy, setBusy] = useState(false)
  const next = nextStep[order.status]
  const placedAgo = Math.max(0, minutes(Date.parse(order.placedAtUtc), now))
  const untilPickup = minutes(now, Date.parse(order.pickupLocal))

  async function go(to: OrderStatus, why?: CancelReason) {
    setBusy(true)
    await onChange(order, to, why)
    setBusy(false)
    setAsking(null)
    setReason(null)
  }

  function primary() {
    if (!next) {
      return
    }
    // A Ready that texts the customer cannot be taken back: ask first (kitchen-orders K6).
    if (next.to === 'ready' && order.textConsent) {
      setAsking('ready')
      return
    }
    void go(next.to)
  }

  return (
    <article
      aria-labelledby={titleId}
      className={`rounded-xl border bg-white p-4 shadow-sm ${isNew ? 'border-brand-600 ring-2 ring-brand-600/30' : 'border-slate-200'}`}
    >
      <div className="flex items-start justify-between gap-3">
        <h3 id={titleId} className="text-2xl font-bold tracking-tight">
          {order.number}
          {isNew && <span className="ml-2 rounded-full bg-brand-600 px-2 py-0.5 align-middle text-xs font-semibold text-white">New</span>}
        </h3>
        <p className="text-right text-sm">
          <span className="block font-semibold">Pickup {formatLocalClock(order.pickupLocal)}</span>
          {order.pickupChangedFrom && (
            <span className="block text-xs font-semibold text-brand-700">Time changed (was {formatLocalClock(order.pickupChangedFrom)})</span>
          )}
          <span className={untilPickup < 0 ? 'font-semibold text-safety-fg' : 'text-slate-600'}>
            {untilPickup < 0 ? `late ${-untilPickup} min` : `in ${untilPickup} min`}
          </span>
        </p>
      </div>

      <ul className="mt-3 space-y-2 text-sm">
        {order.lines.map((line, index) => (
          <li key={index}>
            <span className="font-semibold">
              {line.quantity} × {line.itemName}
            </span>
            {line.choices.length > 0 && <span className="text-slate-600"> ({line.choices.join(', ')})</span>}
            {line.note &&
              (line.allergy ? (
                <p className="mt-1 flex items-start gap-2 rounded-lg border border-safety-border bg-safety-bg px-3 py-1.5 text-safety-fg">
                  <Icon name="alert" className="mt-0.5 h-4 w-4 shrink-0" />
                  <span>
                    <strong>Allergy:</strong> {line.note}
                  </span>
                </p>
              ) : (
                <p className="text-slate-600">Note: {line.note}</p>
              ))}
          </li>
        ))}
      </ul>

      <p className="mt-3 text-sm text-slate-600">
        {order.customerName} · {formatMoney(order.totalCents)} · placed {placedAgo === 0 ? 'just now' : `${placedAgo} min ago`}
      </p>
      <p className="mt-2 text-sm">
        <PhoneLink phone={order.customerPhone} who={order.customerName} />
      </p>

      {notice && (
        <p role="status" className="mt-3 rounded-lg border border-urgent-border bg-urgent-bg px-3 py-2 text-sm text-urgent-fg">
          {notice}
        </p>
      )}

      {asking === 'ready' && (
        <div role="group" aria-label={`Confirm ${order.number} ready`} className="mt-3 rounded-lg border border-slate-200 bg-slate-50 p-3">
          <p className="text-sm font-medium">Mark ready and text the customer?</p>
          <div className="mt-2 flex gap-2">
            <Button variant="primary" disabled={busy} onClick={() => void go('ready')}>
              Yes, mark ready
            </Button>
            <Button disabled={busy} onClick={() => setAsking(null)}>
              No
            </Button>
          </div>
        </div>
      )}

      {asking === 'cancel' && (
        <fieldset className="mt-3 rounded-lg border border-slate-200 bg-slate-50 p-3">
          <legend className="px-1 text-sm font-medium">Why is {order.number} cancelled?</legend>
          <div className="mt-1 flex flex-wrap gap-3">
            {reasons.map((r) => (
              <label key={r.value} className="flex items-center gap-2 text-sm">
                <input type="radio" name={`reason-${order.id}`} checked={reason === r.value} onChange={() => setReason(r.value)} className="h-4 w-4" />
                {r.label}
              </label>
            ))}
          </div>
          <div className="mt-3 flex gap-2">
            <Button variant="primary" disabled={busy || reason === null} onClick={() => reason && void go('cancelled', reason)}>
              Cancel order
            </Button>
            <Button disabled={busy} onClick={() => setAsking(null)}>
              Keep order
            </Button>
          </div>
        </fieldset>
      )}

      {asking === null && (
        <div className="mt-4 flex flex-wrap gap-2">
          {next && (
            <Button variant="primary" aria-label={`${next.label} ${order.number}`} className="min-h-12 flex-1 text-base" disabled={busy} onClick={primary}>
              {next.label}
            </Button>
          )}
          <Button aria-label={`Cancel ${order.number}`} className="min-h-12" disabled={busy} onClick={() => setAsking('cancel')}>
            Cancel
          </Button>
        </div>
      )}
    </article>
  )
}

function DoneToday({ orders }: { orders: KitchenOrder[] }) {
  return (
    <details className="rounded-xl border border-slate-200 bg-white p-4">
      <summary className="cursor-pointer text-sm font-semibold">Done today ({orders.length})</summary>
      {orders.length === 0 ? (
        <p className="mt-3 text-sm text-slate-500">Nothing yet.</p>
      ) : (
        <ul className="mt-3 divide-y divide-slate-100 text-sm">
          {orders.map((o) => (
            <li key={o.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
              <Link to={`/conversations/${encodeURIComponent(o.conversationId)}`} className="font-semibold text-brand-700 underline">
                {o.number}
              </Link>
              <span className="text-slate-600">
                {statusNames[o.status]}
                {o.status === 'cancelled' && o.cancelReason ? ` (${reasons.find((r) => r.value === o.cancelReason)?.label.toLowerCase()})` : ''} ·{' '}
                {formatMoney(o.totalCents)}
              </span>
            </li>
          ))}
        </ul>
      )}
    </details>
  )
}
