import { useCallback, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { CallbackTask, KitchenOrder, OrderBoard } from '../api/types.ts'

export type BoardState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'not-restaurant' }
  | { status: 'ready'; board: OrderBoard; callbacks: CallbackTask[]; stale: boolean }

/** How long a new order stays highlighted. */
export const newForMs = 60_000

/**
 * Today's orders, checked every `intervalMs` while the page is visible (kitchen-orders K5), and again as soon as it
 * becomes visible. An order not in the previous answer is new (the first answer marks none); `onNew` is called with
 * them, for the sound. A failed check keeps the last answer and marks it stale.
 */
export function useOrderBoard(onNew: (orders: KitchenOrder[]) => void, intervalMs = 10_000) {
  const api = useApi()
  const [state, setState] = useState<BoardState>({ status: 'loading' })
  const [firstSeen, setFirstSeen] = useState<Record<string, number>>({})
  const seen = useRef<Set<string> | null>(null)
  const notify = useRef(onNew)
  useEffect(() => {
    notify.current = onNew
  }, [onNew])

  const load = useCallback(async () => {
    try {
      // kitchen-callbacks: the callers to call back come with every check; their failure never hides the orders.
      const [board, callbacks] = await Promise.all([api.orders.day(), api.callbacks.day().catch(() => null)])
      const now = Date.now()
      const ids = [...board.orders.map((o) => o.id), ...(callbacks ?? []).filter((c) => c.status === 'open').map((c) => `cb:${c.id}`)]
      if (seen.current === null) {
        seen.current = new Set(ids)
      } else {
        const fresh = ids.filter((id) => !seen.current!.has(id))
        if (fresh.length > 0) {
          fresh.forEach((id) => seen.current!.add(id))
          setFirstSeen((current) => ({ ...current, ...Object.fromEntries(fresh.map((id) => [id, now])) }))
          notify.current(board.orders.filter((o) => fresh.includes(o.id)))
        }
      }
      setState((current) => ({
        status: 'ready',
        board,
        callbacks: callbacks ?? (current.status === 'ready' ? current.callbacks : []),
        stale: false,
      }))
    } catch (error: unknown) {
      if (error instanceof UnauthorizedError) {
        return // the API client already sends the person to sign in
      }
      const notRestaurant = (error as { status?: number }).status === 404
      setState((current) =>
        notRestaurant ? { status: 'not-restaurant' } : current.status === 'ready' ? { ...current, stale: true } : { status: 'error' },
      )
    }
  }, [api])

  useEffect(() => {
    void load()
    const timer = setInterval(() => {
      if (document.visibilityState === 'visible') {
        void load()
      }
    }, intervalMs)
    const onVisible = () => {
      if (document.visibilityState === 'visible') {
        void load()
      }
    }
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [load, intervalMs])

  /** Puts a changed order in place at once, before the next check. */
  const replace = useCallback((order: KitchenOrder) => {
    setState((current) =>
      current.status === 'ready'
        ? { ...current, board: { ...current.board, orders: current.board.orders.map((o) => (o.id === order.id ? order : o)) } }
        : current,
    )
  }, [])

  /** Puts a changed callback task in place at once. */
  const replaceCallback = useCallback((task: CallbackTask) => {
    setState((current) =>
      current.status === 'ready' ? { ...current, callbacks: current.callbacks.map((c) => (c.id === task.id ? task : c)) } : current,
    )
  }, [])

  return { state, firstSeen, refresh: load, replace, replaceCallback }
}
