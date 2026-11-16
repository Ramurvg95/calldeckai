import { useCallback, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { KitchenOrder, OrderBoard } from '../api/types.ts'

export type BoardState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'not-restaurant' }
  | { status: 'ready'; board: OrderBoard; stale: boolean }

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
      const board = await api.orders.day()
      const now = Date.now()
      if (seen.current === null) {
        seen.current = new Set(board.orders.map((o) => o.id))
      } else {
        const fresh = board.orders.filter((o) => !seen.current!.has(o.id))
        if (fresh.length > 0) {
          fresh.forEach((o) => seen.current!.add(o.id))
          setFirstSeen((current) => ({ ...current, ...Object.fromEntries(fresh.map((o) => [o.id, now])) }))
          notify.current(fresh)
        }
      }
      setState({ status: 'ready', board, stale: false })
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

  return { state, firstSeen, refresh: load, replace }
}
