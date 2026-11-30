import { act, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { CallbackTask, KitchenOrder, OrderBoard } from '../api/types.ts'
import { demoBusiness, memberHandlers, restaurantBusiness } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

// One starting point for every order's times: "placed 4.5 min ago" reads as 4 min whenever the page takes its clock.
const base = Date.now()

function order(overrides: Partial<KitchenOrder> = {}): KitchenOrder {
  const now = base - 30_000
  return {
    id: 'ord-1',
    number: 'C-101',
    status: 'placed',
    version: 1,
    placedAtUtc: new Date(now - 4 * 60_000).toISOString(),
    pickupLocal: new Date(now + 16 * 60_000).toISOString(),
    acceptedAtUtc: null,
    readyAtUtc: null,
    pickedUpAtUtc: null,
    cancelledAtUtc: null,
    cancelReason: null,
    lines: [
      { itemName: 'Chicken biryani', quantity: 2, choices: ['Family', 'Hot'], note: null, allergy: false, lineTotalCents: 5200 },
      { itemName: 'Mango lassi', quantity: 1, choices: [], note: 'peanut allergy', allergy: true, lineTotalCents: 450 },
    ],
    subtotalCents: 5650,
    taxCents: 466,
    totalCents: 6116,
    customerName: 'Priya',
    customerPhone: '+12175550142',
    textConsent: false,
    conversationId: 'conv-1',
    ...overrides,
  }
}

function board(orders: KitchenOrder[], summary = { orders: orders.filter((o) => o.status !== 'cancelled').length, revenueCents: 0 }): OrderBoard {
  return { date: '2026-11-13', timeZone: 'America/Chicago', summary, orders }
}

/** Serves GET /api/orders from `current()` and records each status change; `respond` decides the change's answer. */
function ordersApi(
  current: () => OrderBoard,
  respond?: (id: string, body: { status: string; version: number; reason?: string }) => Response,
  callbacks: () => CallbackTask[] = () => [],
) {
  const changes: { id: string; status: string; version: number; reason?: string }[] = []
  const changed = new Map<string, KitchenOrder>() // remembered, as the server would
  let reads = 0
  server.use(
    ...memberHandlers(restaurantBusiness),
    http.get('/api/orders', () => {
      reads++
      const day = current()
      return HttpResponse.json({ ...day, orders: day.orders.map((o) => changed.get(o.id) ?? o) })
    }),
    http.get('/api/callbacks', () => HttpResponse.json(callbacks())),
    http.post('/api/orders/:id/status', async ({ params, request }) => {
      const body = (await request.json()) as { status: string; version: number; reason?: string }
      changes.push({ id: params.id as string, ...body })
      if (respond) {
        return respond(params.id as string, body)
      }
      const before = changed.get(params.id as string) ?? current().orders.find((o) => o.id === params.id)!
      const after = { ...before, status: body.status as KitchenOrder['status'], version: body.version + 1, cancelReason: (body.reason ?? null) as KitchenOrder['cancelReason'] }
      changed.set(after.id, after)
      return HttpResponse.json(after)
    }),
  )
  return { changes, reads: () => reads }
}

const column = (name: string) => screen.getByRole('region', { name })

/** A fake Web Audio context that counts the tones played. */
function fakeAudio() {
  const tones: number[] = []
  class FakeAudioContext {
    currentTime = 0
    destination = {}
    resume = () => Promise.resolve()
    createOscillator() {
      const tone = { type: '', frequency: { value: 0 }, connect: () => {}, start: () => tones.push(tone.frequency.value), stop: () => {} }
      return tone
    }
    createGain() {
      return { gain: { setValueAtTime: () => {}, exponentialRampToValueAtTime: () => {} }, connect: () => {} }
    }
  }
  vi.stubGlobal('AudioContext', FakeAudioContext)
  return tones
}

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
  localStorage.clear()
})

// kitchen-orders task 3.1 (design K5–K7), spec kitchen-orders.
describe('orders page', () => {
  it('shows today in three columns, each card with what the kitchen needs', async () => {
    ordersApi(() =>
      board(
        [
          order(),
          order({ id: 'ord-2', number: 'C-102', status: 'accepted', version: 2 }),
          order({ id: 'ord-3', number: 'C-103', status: 'picked_up', version: 4 }),
          order({ id: 'ord-4', number: 'C-104', status: 'cancelled', cancelReason: 'caller_cancelled', version: 2 }),
        ],
        { orders: 3, revenueCents: 18348 },
      ),
    )
    renderApp('/orders', signedIn)

    const card = within(await screen.findByRole('article', { name: /C-101/ }))
    expect(within(column('New')).getByRole('article', { name: /C-101/ })).toBeInTheDocument()
    expect(within(column('Accepted')).getByRole('article', { name: /C-102/ })).toBeInTheDocument()
    expect(within(column('Ready')).getByText('None.')).toBeInTheDocument()
    expect(card.getByText('2 × Chicken biryani')).toBeInTheDocument()
    expect(card.getByText('Allergy:').closest('p')).toHaveTextContent('Allergy: peanut allergy')
    expect(card.getByText(/Priya · \$61\.16 · placed 4 min ago/)).toBeInTheDocument()
    expect(card.getByRole('link', { name: 'Call Priya at (217) 555-0142' })).toHaveAttribute('href', 'tel:+12175550142')
    expect(card.getByText(/in 1[56] min/)).toBeInTheDocument()
    expect(screen.getByText('Orders today').nextSibling).toHaveTextContent('3')
    expect(screen.getByText('Revenue today').nextSibling).toHaveTextContent('$183.48')
    expect(screen.getByText('Done today (2)')).toBeInTheDocument()
    expect(screen.getByText(/Cancelled \(caller cancelled\)/)).toBeInTheDocument()
  })

  it('marks a pickup time the caller changed on the call, with the old time', async () => {
    ordersApi(() => board([order({ pickupChangedFrom: '2026-11-30T18:30:00-06:00' }), order({ id: 'ord-2', number: 'C-102' })]))
    renderApp('/orders', signedIn)

    const changed = within(await screen.findByRole('article', { name: /C-101/ }))
    expect(changed.getByText('Time changed (was 6:30 PM)')).toBeInTheDocument()
    expect(within(screen.getByRole('article', { name: /C-102/ })).queryByText(/Time changed/)).not.toBeInTheDocument()
  })

  it('accepts an order with its version, and moves the card', async () => {
    const api = ordersApi(() => board([order()]))
    renderApp('/orders', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Accept C-101' }))

    await waitFor(() => expect(within(column('Accepted')).getByRole('article', { name: /C-101/ })).toBeInTheDocument())
    expect(api.changes).toEqual([{ id: 'ord-1', status: 'accepted', version: 1 }])
  })

  // design K6: a Ready that texts the customer cannot be taken back.
  it('asks before a Ready that texts the customer, and not otherwise', async () => {
    const api = ordersApi(() =>
      board([order({ status: 'accepted', version: 2, textConsent: true }), order({ id: 'ord-2', number: 'C-102', status: 'accepted', version: 2 })]),
    )
    renderApp('/orders', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Mark ready C-101' }))
    const confirm = screen.getByRole('group', { name: 'Confirm C-101 ready' })
    expect(confirm).toHaveTextContent('Mark ready and text the customer?')
    await userEvent.click(within(confirm).getByRole('button', { name: 'No' }))
    expect(api.changes).toEqual([])

    await userEvent.click(screen.getByRole('button', { name: 'Mark ready C-101' }))
    await userEvent.click(screen.getByRole('button', { name: 'Yes, mark ready' }))
    await userEvent.click(screen.getByRole('button', { name: 'Mark ready C-102' })) // no consent: no question

    await waitFor(() => expect(api.changes).toHaveLength(2))
    expect(api.changes.map((c) => [c.id, c.status])).toEqual([
      ['ord-1', 'ready'],
      ['ord-2', 'ready'],
    ])
  })

  // spec "Cancelled"
  it('cancels only with a reason', async () => {
    const api = ordersApi(() => board([order()]))
    renderApp('/orders', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel C-101' }))
    const cancel = screen.getByRole('button', { name: 'Cancel order' })
    expect(cancel).toBeDisabled()
    await userEvent.click(screen.getByLabelText('Item unavailable'))
    await userEvent.click(cancel)

    await waitFor(() => expect(api.changes).toEqual([{ id: 'ord-1', status: 'cancelled', version: 1, reason: 'item_unavailable' }]))
  })

  // spec "Two tablets at once"
  it('shows a change made on another screen instead of overwriting it', async () => {
    let current = board([order()])
    ordersApi(
      () => current,
      () => {
        const accepted = order({ status: 'accepted', version: 2 })
        current = board([accepted])
        return HttpResponse.json({ title: 'This order was updated on another screen.', current: accepted }, { status: 409 })
      },
    )
    renderApp('/orders', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel C-101' }))
    await userEvent.click(screen.getByLabelText('Other'))
    await userEvent.click(screen.getByRole('button', { name: 'Cancel order' }))

    expect(await screen.findByText('Updated on another screen.')).toBeInTheDocument()
    await waitFor(() => expect(within(column('Accepted')).getByRole('article', { name: /C-101/ })).toBeInTheDocument())
  })

  // spec "A new order arrives"
  it('checks every 10 seconds and highlights a new order, with a sound when switched on', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const tones = fakeAudio()
    let orders = [order()]
    ordersApi(() => board(orders))
    renderApp('/orders', signedIn)
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime })

    await screen.findByRole('article', { name: /C-101/ })
    expect(screen.queryByText('New', { selector: 'span' })).not.toBeInTheDocument() // the first answer marks nothing new
    await user.click(screen.getByRole('button', { name: 'Sound off' }))
    expect(screen.getByRole('button', { name: 'Sound on' })).toHaveAttribute('aria-pressed', 'true')
    const afterTest = tones.length // switching on plays it once

    orders = [order({ id: 'ord-2', number: 'C-102', placedAtUtc: new Date().toISOString() }), ...orders]
    await act(() => vi.advanceTimersByTimeAsync(10_000))

    const fresh = await screen.findByRole('article', { name: /C-102/ })
    expect(within(fresh).getByText('New')).toBeInTheDocument()
    expect(tones.length).toBe(afterTest + 2) // two tones for the new order
  })

  it('does not check while the page is hidden', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const api = ordersApi(() => board([order()]))
    renderApp('/orders', signedIn)
    await screen.findByRole('article', { name: /C-101/ })
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden')
    const before = api.reads()

    await act(() => vi.advanceTimersByTimeAsync(30_000))

    expect(api.reads()).toBe(before)
    visibility.mockRestore()
  })

  it('is in the navigation for restaurants only', async () => {
    ordersApi(() => board([]))
    renderApp('/orders', signedIn)
    expect((await screen.findAllByRole('link', { name: 'Orders' }))[0]).toHaveAttribute('aria-current', 'page')
  })

  it('has no Orders entry for home services', async () => {
    server.use(...memberHandlers(demoBusiness), http.get('/api/overview', () => HttpResponse.json(null, { status: 500 })))
    renderApp('/', signedIn)

    await screen.findAllByRole('link', { name: 'Calls' })
    expect(screen.queryByRole('link', { name: 'Orders' })).not.toBeInTheDocument()
  })

  // --- kitchen-callbacks task 3.1 ---

  function callback(overrides: Partial<CallbackTask> = {}): CallbackTask {
    return {
      id: 'cb-1',
      conversationId: 'conv-9',
      reason: 'order_not_finished',
      label: 'Order not finished',
      note: 'Not placed: 1 × Chicken Madras, 1 × Garlic Naan',
      orderNumber: null,
      customerName: 'Ravi',
      phone: '+13125550177',
      createdAtUtc: new Date(base - 5 * 60_000).toISOString(),
      status: 'open',
      version: 1,
      doneAtUtc: null,
      ...overrides,
    }
  }

  it('lists callers to call back with Call, the note and a link to the call, and marks one done', async () => {
    const dones: { id: string; version: number }[] = []
    let tasks = [callback(), callback({ id: 'cb-2', reason: 'change_order', label: 'Change to an order', orderNumber: 'C-104', status: 'done', version: 2 })]
    ordersApi(() => board([order()]), undefined, () => tasks)
    server.use(
      http.post('/api/callbacks/:id/done', async ({ params, request }) => {
        const body = (await request.json()) as { version: number }
        dones.push({ id: params.id as string, ...body })
        tasks = tasks.map((t) => (t.id === params.id ? { ...t, status: 'done' as const, version: body.version + 1 } : t))
        return HttpResponse.json(tasks.find((t) => t.id === params.id))
      }),
    )
    renderApp('/orders', signedIn)

    const section = within(await screen.findByRole('region', { name: 'Call back' }))
    const card = within(section.getByRole('listitem', { name: 'Order not finished: Ravi' }))
    expect(card.getByText('Not placed: 1 × Chicken Madras, 1 × Garlic Naan')).toBeInTheDocument()
    expect(card.getByRole('link', { name: 'Call Ravi at (312) 555-0177' })).toHaveAttribute('href', 'tel:+13125550177')
    expect(card.getByRole('link', { name: 'Open the call' })).toHaveAttribute('href', '/conversations/conv-9')
    expect(section.getByText('Called back today (1)')).toBeInTheDocument()

    await userEvent.click(card.getByRole('button', { name: 'Done: Order not finished, Ravi' }))

    await waitFor(() => expect(section.getByText('Nobody to call back.')).toBeInTheDocument())
    expect(dones).toEqual([{ id: 'cb-1', version: 1 }])
  })

  it('shows a callback done on another screen instead of marking it twice', async () => {
    ordersApi(() => board([]), undefined, () => [callback()])
    server.use(
      http.post('/api/callbacks/:id/done', () =>
        HttpResponse.json({ title: 'This call back was already done on another screen.', current: callback({ status: 'done', version: 2 }) }, { status: 409 }),
      ),
    )
    renderApp('/orders', signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Done: Order not finished, Ravi' }))

    expect(await screen.findByText('Already done on another screen.')).toBeInTheDocument()
    expect(screen.getByText('Called back today (1)')).toBeInTheDocument()
  })

  it('highlights a new callback with the sound, and hides the section when there are none', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const tones = fakeAudio()
    let tasks: CallbackTask[] = []
    ordersApi(() => board([order()]), undefined, () => tasks)
    renderApp('/orders', signedIn)
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime })
    await screen.findByRole('article', { name: /C-101/ })
    expect(screen.queryByRole('region', { name: 'Call back' })).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Sound off' }))
    const afterTest = tones.length

    tasks = [callback({ createdAtUtc: new Date().toISOString() })]
    await act(() => vi.advanceTimersByTimeAsync(10_000))

    const card = await screen.findByRole('listitem', { name: 'Order not finished: Ravi' })
    expect(within(card).getByText('New')).toBeInTheDocument()
    expect(tones.length).toBe(afterTest + 2)
  })
})
