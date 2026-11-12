import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { ConversationDetail } from '../api/types.ts'
import { call, demoBusiness, detail, memberHandlers, placedOrder, restaurantBusiness } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

function detailReturns(body: ConversationDetail) {
  return http.get('/api/conversations/:id', ({ params }) =>
    params.id === body.id ? HttpResponse.json(body) : new HttpResponse(null, { status: 404 }),
  )
}

function section(name: string) {
  return screen.getByRole('region', { name })
}

describe('conversation detail', () => {
  // dashboard-web spec: "Open detail"
  it('opens from the list and shows the summary, transcript and outcome', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations', () => HttpResponse.json({ items: [call({ id: 'conv-1' })], nextCursor: null })),
      detailReturns(detail()),
    )
    renderApp('/calls', signedIn)

    await userEvent.click(await screen.findByRole('link', { name: 'Nov 30, 2026, 9:00 AM' }))

    expect(await screen.findByRole('heading', { name: 'Call on Nov 30, 2026, 9:00 AM' })).toBeInTheDocument()
    expect(within(section('Intake summary')).getByText(/Customer reports active water leak/)).toBeInTheDocument()
    expect(within(section('Transcript')).getByText('Water is coming through my ceiling.')).toBeInTheDocument()
    expect(screen.getByText('Outcome:').nextSibling).toHaveTextContent('Booked')
  })

  it('labels the intake summary as customer-reported, not a diagnosis', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    const summary = within(await screen.findByRole('region', { name: 'Intake summary' }))

    expect(summary.getByText('Customer-reported')).toBeVisible()
    expect(summary.getByText('What the caller said. Not a diagnosis.')).toBeVisible()
    expect(summary.queryByText(/diagnosis:/i)).not.toBeInTheDocument()
  })

  it('shows each answer, marking uncertain ones, and what was not answered', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    const summary = within(await screen.findByRole('region', { name: 'Intake summary' }))

    expect(summary.getByText('Leak location:').nextSibling).toHaveTextContent('ceiling')
    expect(summary.getByText('Started when:').nextSibling).toHaveTextContent('this morning (not sure)')
    expect(summary.getByText('Near electrical:').nextSibling).toHaveTextContent('Not sure')
    expect(summary.getByText('Trade:').nextSibling).toHaveTextContent('Plumbing')
    expect(summary.getByText('Urgency:').nextSibling).toHaveTextContent('Urgent')
    expect(summary.getByText('Not answered: heater age')).toBeInTheDocument()
  })

  it('labels every transcript turn by speaker, in order, with its time into the call', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    const turns = within(await screen.findByRole('region', { name: 'Transcript' })).getAllByRole('listitem')

    expect(turns.map((turn) => turn.textContent)).toEqual([
      "0:00Assistant:Thanks for calling. I'm an AI assistant.",
      '0:03Caller:Water is coming through my ceiling.',
      '1:05Assistant:Is water actively flowing right now?',
    ])
  })

  it('shows the booked appointment in local time', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    const appointment = within(await screen.findByRole('region', { name: 'Appointment booked' }))

    expect(appointment.getByText('When:').nextSibling).toHaveTextContent('Monday, November 30 at 2 PM')
    expect(appointment.getByText('Address:').nextSibling).toHaveTextContent('1 Main St, Springfield 62701')
    expect(screen.queryByRole('region', { name: 'Callback requested' })).not.toBeInTheDocument()
  })

  // phone-ordering task 5.1 (design P7): the order card, with the allergy note highlighted as in the kitchen email.
  it('shows a placed order with its lines, totals, pickup time and allergy note', async () => {
    server.use(
      ...memberHandlers(restaurantBusiness),
      detailReturns(detail({ outcome: 'order_placed', summary: null, appointment: null, order: placedOrder() })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const order = await screen.findByRole('region', { name: 'Order C-101' })
    expect(within(order).getByText('Pickup 6:20 PM')).toBeInTheDocument()
    expect(within(order).getByText('2 × Chicken biryani')).toBeInTheDocument()
    expect(within(order).getByText('Family, Hot')).toBeInTheDocument()
    expect(within(order).getByText('$52.00')).toBeInTheDocument()
    expect(within(order).getByText('Note: extra syrup')).toBeInTheDocument()
    const allergy = within(order).getByText('Allergy:').closest('p')!
    expect(allergy).toHaveTextContent('Allergy: peanut allergy. Check with the customer before cooking.')
    expect(within(order).queryByText('Note: peanut allergy')).not.toBeInTheDocument()
    expect(within(order).getByText('Tax (8.25%)').nextSibling).toHaveTextContent('$5.07')
    expect(within(order).getByText('Total').nextSibling).toHaveTextContent('$66.57')
    expect(within(order).getByText('At pickup')).toBeInTheDocument()
    expect(screen.getByText('Outcome:').nextSibling).toHaveTextContent('Order placed')
  })

  it('shows no order card on a call without an order', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    await screen.findByRole('heading', { name: 'Call on Nov 30, 2026, 9:00 AM' })
    expect(screen.queryByRole('region', { name: /^Order / })).not.toBeInTheDocument()
  })

  it('shows a requested callback', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(
        detail({
          outcome: 'lead_captured',
          appointment: null,
          lead: { id: 'lead-1', name: null, phone: '+15555550123', urgency: 'soon', serviceAddress: null, description: 'Noisy furnace', safetyFlags: [] },
        }),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    const lead = within(await screen.findByRole('region', { name: 'Callback requested' }))

    expect(lead.getByText('Name:').nextSibling).toHaveTextContent('Not given')
    expect(lead.getByText('Phone:').nextSibling).toHaveTextContent('+15555550123')
    expect(lead.getByText('Notes:').nextSibling).toHaveTextContent('Noisy furnace')
  })

  it('shows the safety escalation with a text label and which rule fired', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(
        detail({
          outcome: 'safety_escalated',
          safetyFlags: ['life_safety'],
          appointment: null,
          summary: { ...detail().summary!, escalatedRuleId: 'water_electrical_contact', safetyFlags: ['life_safety'] },
        }),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    // The badge (its icon is decorative) and the outcome both say it, as the spec asks for outcome and flags.
    expect((await screen.findAllByText('Safety escalation'))[0]).toBeVisible()
    expect(screen.getByText('Outcome:').nextSibling).toHaveTextContent('Safety escalation')
    expect(screen.getByText(/escalated for safety \(water electrical contact\)/)).toBeVisible()
  })

  it('explains a post-call safety review flag', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ outcome: 'info_only', safetyFlags: ['safety_review'], appointment: null })))
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText('Safety review')).toBeVisible()
    expect(screen.getByText(/Flagged for safety review/)).toBeVisible()
  })

  it('says when an old part of a long transcript was not stored', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ transcriptTruncated: true })))
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText(/only its most recent part was stored/)).toBeInTheDocument()
  })

  it('handles a call with no summary and no transcript', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ outcome: 'abandoned', summary: null, transcript: [], appointment: null, callerNumber: null })))
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText('No transcript was stored for this call.')).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Intake summary' })).not.toBeInTheDocument()
    expect(screen.getByText('Caller:').nextSibling).toHaveTextContent('Unknown')
  })

  // dashboard-web spec: "Conversation not found"
  it('shows a not-found message for a 404', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ id: 'someone-else' })))
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText('This call was not found.')).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Transcript' })).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'All calls' })).toHaveAttribute('href', '/calls') // the list moved (dashboard-redesign V2)
  })

  it('shows loading, then an error with a retry that loads the call', async () => {
    let failures = 1
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations/:id', () =>
        failures-- > 0 ? new HttpResponse(null, { status: 500 }) : HttpResponse.json(detail()),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText('Loading call…')).toBeInTheDocument()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('This call could not be loaded.')

    await userEvent.click(within(alert).getByRole('button', { name: 'Try again' }))

    expect(await screen.findByRole('region', { name: 'Transcript' })).toBeInTheDocument()
  })

  it('requests the id from the address', async () => {
    let requested: string | undefined
    server.use(
      ...memberHandlers(),
      http.get('/api/conversations/:id', ({ params }) => {
        requested = String(params.id)
        return HttpResponse.json(detail({ id: String(params.id) }))
      }),
    )
    renderApp('/conversations/conv-42', signedIn)

    await screen.findByRole('region', { name: 'Transcript' })
    expect(requested).toBe('conv-42')
  })

  // business-notifications spec: "Notification status is visible on the call"
  it('shows a sent email alert with its local time and recipients', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(detail({ notifications: [{ kind: 'safety', status: 'sent', sentAtUtc: '2026-11-30T15:01:00Z', recipients: 2, reason: null }] })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const alerts = within(await screen.findByRole('region', { name: 'Email alerts' }))

    expect(alerts.getByText('Safety alert: Email alert sent at Nov 30, 2026, 9:01 AM to 2 addresses')).toBeInTheDocument()
  })

  it('shows a failed email alert as not sent, with the reason', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(detail({ notifications: [{ kind: 'urgent_booking', status: 'failed', sentAtUtc: null, recipients: 0, reason: 'unavailable' }] })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const alerts = within(await screen.findByRole('region', { name: 'Email alerts' }))

    expect(alerts.getByText('Urgent booking alert: Email alert not sent: delivery failed (unavailable)')).toBeInTheDocument()
  })

  it('shows an alert skipped because no address is set', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(detail({ notifications: [{ kind: 'urgent_callback', status: 'skipped', sentAtUtc: null, recipients: 0, reason: 'no_address' }] })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const alerts = within(await screen.findByRole('region', { name: 'Email alerts' }))

    expect(alerts.getByText('Urgent callback alert: Email alert not sent: no notification address is set')).toBeInTheDocument()
  })

  it('has no alerts section for a call without alerts', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    await screen.findByRole('region', { name: 'Transcript' })
    expect(screen.queryByRole('region', { name: 'Email alerts' })).not.toBeInTheDocument()
  })

  it('warns on every page while no notification address is set', async () => {
    server.use(...memberHandlers({ ...demoBusiness, notificationsConfigured: false }), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    expect(await screen.findByText(/No notification address is set/)).toBeInTheDocument()
  })

  it('does not warn when an address is set', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    await screen.findByRole('region', { name: 'Transcript' })
    expect(screen.queryByText(/No notification address is set/)).not.toBeInTheDocument()
  })

  // live-transfer spec: "Dashboard shows the transfer"
  it('shows a transferred call with the time', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ transfer: { status: 'transferring', atUtc: '2026-11-30T15:02:00Z', reason: null } })))
    renderApp('/conversations/conv-1', signedIn)

    const transfer = within(await screen.findByRole('region', { name: 'Asked for a person' }))

    expect(transfer.getByText('Transferred to a person at Nov 30, 2026, 9:02 AM.')).toBeInTheDocument()
  })

  it('asks for a callback when the transfer was not answered', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ transfer: { status: 'not_answered', atUtc: '2026-11-30T15:02:00Z', reason: 'no_answer' } })))
    renderApp('/conversations/conv-1', signedIn)

    const transfer = within(await screen.findByRole('region', { name: 'Asked for a person' }))

    expect(transfer.getByText(/was not answered \(no answer\)\. Call the customer back\./)).toBeInTheDocument()
  })

  it('shows a refused transfer with the reason', async () => {
    server.use(...memberHandlers(), detailReturns(detail({ transfer: { status: 'refused', atUtc: '2026-11-30T15:02:00Z', reason: 'outside_hours' } })))
    renderApp('/conversations/conv-1', signedIn)

    const transfer = within(await screen.findByRole('region', { name: 'Asked for a person' }))

    expect(transfer.getByText(/nobody was available \(outside hours\)\. A callback was offered\./)).toBeInTheDocument()
  })

  it('names the transfer alert', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(detail({ notifications: [{ kind: 'transfer_requested', status: 'sent', sentAtUtc: '2026-11-30T15:02:00Z', recipients: 1, reason: null }] })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const alerts = within(await screen.findByRole('region', { name: 'Email alerts' }))

    expect(alerts.getByText('Transfer alert: Email alert sent at Nov 30, 2026, 9:02 AM to 1 address')).toBeInTheDocument()
  })

  it('has no transfer section when the caller did not ask for a person', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    await screen.findByRole('region', { name: 'Transcript' })
    expect(screen.queryByRole('region', { name: 'Asked for a person' })).not.toBeInTheDocument()
  })

  // caller-confirmations task 3.2: sent, declined, failed and opted out
  it('shows each text to the caller with its status, apart from the email alerts', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(
        detail({
          notifications: [
            { kind: 'urgent_booking', status: 'sent', sentAtUtc: '2026-11-30T15:02:00Z', recipients: 1, reason: null },
            { kind: 'booking_confirmation', status: 'sent', sentAtUtc: '2026-11-30T15:02:00Z', recipients: 1, reason: null },
            { kind: 'callback_confirmation', status: 'skipped', sentAtUtc: null, recipients: 0, reason: 'no_consent' },
          ],
        }),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    const texts = within(await screen.findByRole('region', { name: 'Texts to the caller' }))

    expect(texts.getByText('Booking confirmation: Text sent at Nov 30, 2026, 9:02 AM')).toBeInTheDocument()
    expect(texts.getByText('Callback confirmation: Not sent: the caller did not ask for one')).toBeInTheDocument()
    expect(within(section('Email alerts')).queryByText(/confirmation/)).not.toBeInTheDocument()
  })

  it('shows a failed and an opted-out text', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(
        detail({
          notifications: [
            { kind: 'booking_confirmation', status: 'failed', sentAtUtc: null, recipients: 0, reason: 'unavailable' },
            { kind: 'callback_confirmation', status: 'skipped', sentAtUtc: null, recipients: 0, reason: 'opted_out' },
          ],
        }),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    const texts = within(await screen.findByRole('region', { name: 'Texts to the caller' }))

    expect(texts.getByText('Booking confirmation: Not sent: delivery failed (unavailable)')).toBeInTheDocument()
    expect(texts.getByText('Callback confirmation: Not sent: the caller has opted out of texts')).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Email alerts' })).not.toBeInTheDocument()
  })

  // smoother-call-turns task 3.3: "Unmeasured latency is not zero"
  it('shows the call timing, with unmeasured parts as unknown', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(
        detail({
          latency: {
            turns: 2,
            turnAverageMs: 1418,
            turnMaxMs: 1892,
            transcriberAverageMs: 334,
            endpointingAverageMs: 101,
            modelAverageMs: null,
            voiceAverageMs: null,
          },
        }),
      ),
    )
    renderApp('/conversations/conv-1', signedIn)

    const timing = await screen.findByText(/Call timing:/)

    expect(timing).toHaveTextContent(
      'Call timing: average reply 1.4 s, slowest 1.9 s over 2 replies (speech recognition 0.3 s, end of speech 0.1 s, AI model unknown, voice unknown)',
    )
  })

  it('shows no timing for a call without it', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    await screen.findByRole('region', { name: 'Transcript' })
    expect(screen.queryByText(/Call timing:/)).not.toBeInTheDocument()
  })

  // --- dashboard-redesign task 3.1: the detail layout (design V5) ---

  it('shows the transcript as messages, the caller and the assistant told apart', async () => {
    server.use(...memberHandlers(), detailReturns(detail()))
    renderApp('/conversations/conv-1', signedIn)

    const turns = within(await screen.findByRole('region', { name: 'Transcript' })).getAllByRole('listitem')

    expect(turns.map((t) => t.dataset.speaker)).toEqual(['assistant', 'caller', 'assistant'])
    expect(within(turns[1]!).getByText('Caller')).toBeVisible()
    expect(within(turns[1]!).getByText('Water is coming through my ceiling.')).toBeVisible()
  })

  it('shows the outcome, urgency and safety as pills in the header', async () => {
    server.use(
      ...memberHandlers(),
      detailReturns(detail({ outcome: 'safety_escalated', safetyFlags: ['life_safety'], appointment: null })),
    )
    renderApp('/conversations/conv-1', signedIn)

    const header = within((await screen.findByRole('heading', { name: /Call on/ })).closest('header')!)

    expect(header.getAllByText('Safety escalation').length).toBeGreaterThanOrEqual(1)
    expect(header.getByText('Urgent')).toBeVisible()
    expect(header.getByText('Active water leak · Plumbing')).toBeVisible()
  })
})
