import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { BusinessSettings, Me, SettingsView } from '../api/types.ts'
import { demoBusiness, memberHandlers, sessionHandler } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const settings: BusinessSettings = {
  businessName: 'Main Street Home Services',
  timeZone: 'America/Chicago',
  hours: [
    { day: 'monday', opens: '08:00', closes: '17:00' },
    { day: 'tuesday', opens: '08:00', closes: '17:00' },
    { day: 'wednesday', opens: '08:00', closes: '17:00' },
  ],
  serviceAreaDescription: 'Springfield',
  servicedPostalCodes: ['62701', '62702'],
  greeting: 'Thanks for calling. How can I help?',
  approvedGuidance: '',
  additionalInstructions: '',
  enabledTrades: ['plumbing'],
  notificationEmails: ['owner@example.com'],
  transferNumber: null,
  transferHours: null,
}

function view(overrides: Partial<SettingsView> = {}, settingsOverrides: Partial<BusinessSettings> = {}): SettingsView {
  return {
    version: 3,
    updatedAtUtc: '2026-11-10T15:02:00Z', // 9:02 AM in Chicago
    updatedBy: 'self',
    greetingAsSpoken: "Hi, you've reached the AI assistant for Main Street Home Services. Thanks for calling. How can I help?",
    limits: { businessName: 100, greeting: 300, serviceAreaDescription: 500, approvedGuidance: 2000, additionalInstructions: 1000, servicedPostalCodes: 500, notificationEmails: 5 },
    availableTrades: ['electrical', 'hvac', 'plumbing'],
    settings: { ...settings, ...settingsOverrides },
    ...overrides,
  }
}

interface Saved {
  version: number
  settings: BusinessSettings
}

/** Serves GET /api/settings and records each PUT body; `respond` decides the PUT's answer. */
function settingsApi(initial: SettingsView = view(), respond?: (body: Saved) => Response | Promise<Response>, me: Me = demoBusiness) {
  const puts: Saved[] = []
  let meCalls = 0
  server.use(
    sessionHandler(me),
    http.get('/api/me', () => {
      meCalls++
      return HttpResponse.json(me)
    }),
    http.get('/api/settings', () => HttpResponse.json(initial)),
    http.put('/api/settings', async ({ request }) => {
      const body = (await request.json()) as Saved
      puts.push(body)
      return respond ? respond(body) : HttpResponse.json(view({ version: body.version + 1, updatedAtUtc: '2026-11-10T16:00:00Z' }, body.settings))
    }),
  )
  return { puts, meCalls: () => meCalls }
}

async function openSettings() {
  const app = renderApp('/settings', signedIn)
  await screen.findByRole('region', { name: 'Business' })
  return app
}

const saveButton = () => screen.queryByRole('button', { name: 'Save changes' })

async function save() {
  await userEvent.click(saveButton()!)
}

const lastPut = (puts: Saved[]) => puts.at(-1)!.settings

describe('settings page', () => {
  // --- task 3.1: the page, the save bar, discard and saved ---

  it('is in the sidebar and shows when it was last saved', async () => {
    settingsApi()
    await openSettings()

    expect(screen.getAllByRole('link', { name: 'Settings' })[0]).toHaveAttribute('aria-current', 'page')
    expect(screen.getByRole('heading', { level: 1, name: 'Settings' })).toBeInTheDocument()
    expect(screen.getByText('Last saved Nov 10, 2026, 9:02 AM by you.')).toBeInTheDocument()
    expect(screen.getByText('Changes apply from the next call.')).toBeInTheDocument()
  })

  it('names another member only as "another member"', async () => {
    settingsApi(view({ updatedBy: 'other' }))
    await openSettings()

    expect(screen.getByText('Last saved Nov 10, 2026, 9:02 AM by another member.')).toBeInTheDocument()
  })

  it('shows the save bar only after a change', async () => {
    settingsApi()
    await openSettings()
    expect(saveButton()).not.toBeInTheDocument()

    await userEvent.type(screen.getByLabelText('Business name'), ' LLC')

    expect(screen.getByText('You have unsaved changes.')).toBeInTheDocument()
    expect(saveButton()).toBeEnabled()
  })

  it('Discard shows the saved settings again', async () => {
    settingsApi()
    await openSettings()
    const greeting = screen.getByLabelText('Greeting')

    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'Hello there.')
    await userEvent.click(screen.getByRole('button', { name: 'Discard' }))

    expect(greeting).toHaveValue('Thanks for calling. How can I help?')
    expect(saveButton()).not.toBeInTheDocument()
  })

  it('saves with the version it was based on, says so, and reloads the business', async () => {
    const api = settingsApi()
    await openSettings()
    const meBefore = api.meCalls()

    await userEvent.type(screen.getByLabelText('Business name'), ' LLC')
    await save()

    expect(await screen.findByRole('status', { name: '' })).toHaveTextContent('Settings saved. Changes apply from the next call.')
    expect(api.puts).toHaveLength(1)
    expect(api.puts[0]!.version).toBe(3)
    expect(lastPut(api.puts).businessName).toBe('Main Street Home Services LLC')
    expect(screen.getByText('Last saved Nov 10, 2026, 10:00 AM by you.')).toBeInTheDocument()
    expect(saveButton()).not.toBeInTheDocument()
    await waitFor(() => expect(api.meCalls()).toBe(meBefore + 1))
  })

  it('says when the business has no settings yet', async () => {
    server.use(
      ...memberHandlers(),
      http.get('/api/settings', () => HttpResponse.json({ title: 'This business has no settings yet. Contact support to set it up.' }, { status: 404 })),
    )
    renderApp('/settings', signedIn)

    expect(await screen.findByRole('alert')).toHaveTextContent('This business has no settings yet. Contact support to set it up.')
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument()
  })

  // --- task 3.2: the sections ---

  it('saves every section', async () => {
    const api = settingsApi()
    await openSettings()

    const name = screen.getByLabelText('Business name')
    await userEvent.clear(name)
    await userEvent.type(name, 'Rapid Plumbing')
    const greeting = screen.getByLabelText('Greeting')
    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'Thanks for calling Rapid.')
    await userEvent.selectOptions(screen.getByLabelText('Time zone'), 'America/Denver')
    const area = screen.getByLabelText('Description')
    await userEvent.clear(area)
    await userEvent.type(area, 'Denver metro')
    const postal = screen.getByLabelText('Postal codes served')
    await userEvent.clear(postal)
    await userEvent.type(postal, '80202{enter}80203, 80204')
    await userEvent.click(screen.getByRole('checkbox', { name: 'HVAC' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Plumbing' }))
    await userEvent.type(screen.getByLabelText('Approved tips'), 'The shut-off is near the meter.')
    await userEvent.type(screen.getByLabelText('Extra instructions'), 'Use first names.')
    await userEvent.type(screen.getByLabelText('Transfer number'), '+13035550142')
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts)).toEqual({
      ...settings,
      businessName: 'Rapid Plumbing',
      greeting: 'Thanks for calling Rapid.',
      timeZone: 'America/Denver',
      serviceAreaDescription: 'Denver metro',
      servicedPostalCodes: ['80202', '80203', '80204'],
      enabledTrades: ['hvac'],
      approvedGuidance: 'The shut-off is near the meter.',
      additionalInstructions: 'Use first names.',
      transferNumber: '+13035550142',
      announceAi: true, // natural-greeting: an older view without it reads as on, and is sent
    })
  })

  it('previews the greeting as callers hear it, adding the AI disclosure only when needed', async () => {
    settingsApi()
    await openSettings()
    const preview = () => screen.getByRole('note', { name: 'Callers hear' })
    const greeting = screen.getByLabelText('Greeting')

    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'Thanks for calling.')
    expect(preview()).toHaveTextContent("“Hi, you've reached the AI assistant for Main Street Home Services. Thanks for calling.”")

    await userEvent.clear(greeting)
    await userEvent.type(greeting, "Hi, I'm the AI assistant for Main Street.")
    expect(preview()).toHaveTextContent("“Hi, I'm the AI assistant for Main Street.”")
  })

  // natural-greeting: switched off, callers hear only the greeting; it is saved; the honesty note is shown.
  it('can switch off saying it is an AI assistant at the start of calls', async () => {
    const api = settingsApi()
    await openSettings()
    const preview = () => screen.getByRole('note', { name: 'Callers hear' })
    const announce = screen.getByLabelText('Say it is an AI assistant at the start of calls')
    expect(announce).toBeChecked()
    expect(announce).toHaveAccessibleDescription(/still says it is an AI assistant if a caller asks, and never says it is a person/)

    await userEvent.click(announce)
    expect(preview()).toHaveTextContent('“Thanks for calling. How can I help?”')
    expect(preview()).not.toHaveTextContent('AI assistant')
    await save()

    await screen.findByText(/Settings saved/)
    expect(lastPut(api.puts).announceAi).toBe(false)
  })

  it('shows the limits', async () => {
    settingsApi()
    await openSettings()

    expect(screen.getByLabelText('Business name')).toHaveAccessibleDescription('25 of 100 characters')
    expect(screen.getByLabelText('Greeting')).toHaveAccessibleDescription('What the assistant says when it answers a call. 35 of 300 characters')
    expect(screen.getByLabelText('Greeting')).toHaveAttribute('maxLength', '300')
    expect(screen.getByText('2 of 500 postal codes')).toBeInTheDocument()
  })

  it('adds and removes alert addresses, up to the limit', async () => {
    const api = settingsApi(view({}, { notificationEmails: ['a@example.com', 'b@example.com', 'c@example.com', 'd@example.com'] }))
    await openSettings()
    const alerts = within(screen.getByRole('region', { name: 'Alerts' }))

    await userEvent.click(alerts.getByRole('button', { name: 'Add address' }))
    await userEvent.type(alerts.getByLabelText('Alert address 5'), 'e@example.com')
    expect(alerts.getByRole('button', { name: 'Add address' })).toBeDisabled()
    await userEvent.click(alerts.getByRole('button', { name: 'Remove alert address 2' }))
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts).notificationEmails).toEqual(['a@example.com', 'c@example.com', 'd@example.com', 'e@example.com'])
  })

  it('warns when no alert address is set', async () => {
    settingsApi(view({}, { notificationEmails: [] }))
    await openSettings()

    expect(screen.getByText('No addresses: urgent calls are not emailed to anyone.')).toBeInTheDocument()
  })

  it('sends custom transfer hours, starting from the opening hours', async () => {
    const api = settingsApi()
    await openSettings()

    await userEvent.click(screen.getByRole('radio', { name: 'Custom hours' }))
    const transfers = within(screen.getByRole('region', { name: 'Transfers' }))
    await userEvent.click(transfers.getByRole('checkbox', { name: 'Open on Wednesday' }))
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts).transferHours).toEqual(settings.hours.slice(0, 2))
    expect(lastPut(api.puts).hours).toEqual(settings.hours)
  })

  // --- task 3.3: the hours editor ---

  it('closes a day', async () => {
    const api = settingsApi()
    await openSettings()
    const tuesday = within(screen.getByRole('group', { name: 'Tuesday' }))

    await userEvent.click(tuesday.getByRole('checkbox', { name: 'Open on Tuesday' }))
    expect(tuesday.getByText('Closed')).toBeInTheDocument()
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts).hours.map((h) => h.day)).toEqual(['monday', 'wednesday'])
  })

  it('adds a second interval, for a lunch break', async () => {
    const api = settingsApi()
    await openSettings()
    const monday = within(screen.getByRole('group', { name: 'Monday' }))

    fireEvent.change(monday.getByLabelText('Monday closes'), { target: { value: '12:00' } })
    await userEvent.click(monday.getByRole('button', { name: 'Add hours on Monday' }))
    fireEvent.change(monday.getByLabelText('Monday opens (2)'), { target: { value: '13:00' } })
    fireEvent.change(monday.getByLabelText('Monday closes (2)'), { target: { value: '17:30' } })
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts).hours.filter((h) => h.day === 'monday')).toEqual([
      { day: 'monday', opens: '08:00', closes: '12:00' },
      { day: 'monday', opens: '13:00', closes: '17:30' },
    ])
  })

  it('copies Monday to the other weekdays', async () => {
    const api = settingsApi()
    await openSettings()
    const hours = within(screen.getByRole('region', { name: 'Opening hours' }))

    fireEvent.change(hours.getByLabelText('Monday opens'), { target: { value: '07:00' } })
    await userEvent.click(hours.getByRole('button', { name: 'Copy Monday to weekdays' }))
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(api.puts).hours).toEqual(
      ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'].map((day) => ({ day, opens: '07:00', closes: '17:00' })),
    )
  })

  it('says at once when a day closes before it opens', async () => {
    settingsApi()
    await openSettings()
    const monday = within(screen.getByRole('group', { name: 'Monday' }))

    fireEvent.change(monday.getByLabelText('Monday closes'), { target: { value: '07:00' } })

    expect(monday.getByText('Closes must be after opens.')).toBeInTheDocument()
    expect(monday.getByLabelText('Monday opens')).toBeInvalid()
  })

  it("shows the server's error for an interval on its day", async () => {
    settingsApi(view({}, { hours: [settings.hours[0]!, settings.hours[2]!] }), () =>
      HttpResponse.json({ title: 'Some settings are not valid. Nothing was saved.', errors: { 'hours[1]': ['Wednesday closes at 17:00, which is not after it opens at 18:00.'] } }, { status: 400 }),
    )
    await openSettings()

    await userEvent.type(screen.getByLabelText('Business name'), '!')
    await save()

    const wednesday = within(screen.getByRole('group', { name: 'Wednesday' }))
    expect(await wednesday.findByText('Wednesday closes at 17:00, which is not after it opens at 18:00.')).toBeInTheDocument()
    expect(within(screen.getByRole('group', { name: 'Monday' })).queryByText(/closes at/)).not.toBeInTheDocument()
  })

  // --- task 3.4: errors, conflicts and leaving ---

  it('shows an error at its field, keeps the other edits and moves focus there', async () => {
    const api = settingsApi(view(), () =>
      HttpResponse.json(
        { title: 'Some settings are not valid. Nothing was saved.', errors: { notificationEmails: ["'owner(at)example' is not a valid email address."] } },
        { status: 400 },
      ),
    )
    await openSettings()
    const greeting = screen.getByLabelText('Greeting')
    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'New greeting.')
    const address = screen.getByLabelText('Alert address 1')
    await userEvent.clear(address)
    await userEvent.type(address, 'owner(at)example')
    await save()

    const alerts = within(screen.getByRole('region', { name: 'Alerts' }))
    expect(await alerts.findByText("'owner(at)example' is not a valid email address.")).toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent("Some settings need attention. Nothing was saved.'owner(at)example' is not a valid email address.")
    await waitFor(() => expect(screen.getByLabelText('Alert address 1')).toHaveFocus())
    expect(greeting).toHaveValue('New greeting.')
    expect(api.puts).toHaveLength(1)
    expect(saveButton()).toBeEnabled()
  })

  it('says when someone else saved first, and loads their version', async () => {
    const theirs = view({ version: 4, updatedBy: 'other', updatedAtUtc: '2026-11-10T15:30:00Z' }, { greeting: 'Their greeting.' })
    settingsApi(view(), () => HttpResponse.json({ title: 'Someone else saved these settings. Your changes were not saved.', current: theirs }, { status: 409 }))
    await openSettings()

    const greeting = screen.getByLabelText('Greeting')
    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'My greeting.')
    await save()

    expect(await screen.findByRole('alert')).toHaveTextContent('Someone else saved these settings on Nov 10, 2026, 9:30 AM. Your changes were not saved.')
    expect(greeting).toHaveValue('My greeting.')
    await userEvent.click(screen.getByRole('button', { name: 'Load their version' }))

    expect(screen.getByLabelText('Greeting')).toHaveValue('Their greeting.')
    expect(screen.getByText('Last saved Nov 10, 2026, 9:30 AM by another member.')).toBeInTheDocument()
    expect(saveButton()).not.toBeInTheDocument()
  })

  it('keeps my changes after a conflict, and the next save is based on their version', async () => {
    const theirs = view({ version: 4, updatedBy: 'other' }, { greeting: 'Their greeting.' })
    let first = true
    const api = settingsApi(view(), (body) => {
      if (first) {
        first = false
        return HttpResponse.json({ title: 'Conflict', current: theirs }, { status: 409 })
      }
      return HttpResponse.json(view({ version: body.version + 1 }, body.settings))
    })
    await openSettings()
    const greeting = screen.getByLabelText('Greeting')
    await userEvent.clear(greeting)
    await userEvent.type(greeting, 'My greeting.')
    await save()

    await userEvent.click(await screen.findByRole('button', { name: 'Keep my changes' }))
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(api.puts.map((p) => [p.version, p.settings.greeting])).toEqual([
      [3, 'My greeting.'],
      [4, 'My greeting.'],
    ])
  })

  it('asks before leaving with unsaved changes', async () => {
    settingsApi()
    server.use(http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null, scanLimitReached: false })))
    const { router } = await openSettings()
    await userEvent.type(screen.getByLabelText('Business name'), '!')

    await userEvent.click(screen.getAllByRole('link', { name: 'Calls' })[0]!)
    const dialog = await screen.findByRole('alertdialog', { name: 'Leave without saving?' })
    await userEvent.click(within(dialog).getByRole('button', { name: 'Stay' }))
    expect(router.state.location.pathname).toBe('/settings')
    expect(screen.getByLabelText('Business name')).toHaveValue('Main Street Home Services!')

    await userEvent.click(screen.getAllByRole('link', { name: 'Calls' })[0]!)
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/calls'))
  })

  it('leaves without asking when nothing changed', async () => {
    settingsApi()
    server.use(http.get('/api/conversations', () => HttpResponse.json({ items: [], nextCursor: null, scanLimitReached: false })))
    const { router } = await openSettings()

    await userEvent.click(screen.getAllByRole('link', { name: 'Calls' })[0]!)

    await waitFor(() => expect(router.state.location.pathname).toBe('/calls'))
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  // business-types task 3.2, spec "Restaurant settings".
  it('shows a restaurant every shared section but not Services', async () => {
    settingsApi(view({}, { businessType: 'restaurant', enabledTrades: [] }))
    await openSettings()

    for (const section of ['Business', 'Opening hours', 'Service area', 'What the assistant may say', 'Alerts', 'Transfers']) {
      expect(screen.getByRole('region', { name: section })).toBeInTheDocument()
    }
    expect(screen.queryByRole('region', { name: 'Services' })).not.toBeInTheDocument()
  })

  it('shows home services the Services section', async () => {
    settingsApi(view({}, { businessType: 'home_services' }))
    await openSettings()

    expect(screen.getByRole('region', { name: 'Services' })).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Phone orders' })).not.toBeInTheDocument()
  })

  // --- phone-ordering task 5.1: the "Phone orders" card (design P7) ---

  const restaurant = { businessType: 'restaurant' as const, enabledTrades: [] }
  const ordering = { acceptingOrders: true, taxRateBasisPoints: 825, prepMinutes: 20, lastOrderMinutesBeforeClose: 15, maxItems: 30, maxTotalCents: 30000, acceptOrdersAhead: false }

  it('shows a restaurant its phone-order settings as typed values', async () => {
    settingsApi(view({}, { ...restaurant, ordering }))
    await openSettings()

    const card = screen.getByRole('region', { name: 'Phone orders' })
    expect(within(card).getByLabelText('Take orders by phone')).toBeChecked()
    expect(within(card).getByLabelText('Tax rate')).toHaveValue('8.25')
    expect(within(card).getByLabelText('Preparation time')).toHaveValue('20')
    expect(within(card).getByLabelText('Largest order total')).toHaveValue('300')
    expect(within(card).getByText(/Orders are for pickup and paid at pickup/)).toBeInTheDocument()
  })

  it('saves the tax rate in basis points and the largest total in cents', async () => {
    const { puts } = settingsApi(view({}, { ...restaurant, ordering }))
    await openSettings()

    await userEvent.clear(screen.getByLabelText('Tax rate'))
    await userEvent.type(screen.getByLabelText('Tax rate'), '7.5')
    await userEvent.clear(screen.getByLabelText('Largest order total'))
    await userEvent.type(screen.getByLabelText('Largest order total'), '$1,250.50')
    await userEvent.click(screen.getByLabelText('Take orders by phone'))
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(puts).ordering).toEqual({ ...ordering, acceptingOrders: false, taxRateBasisPoints: 750, maxTotalCents: 125050 })
  })

  // ordering-hours task 1.3: the orders-ahead switch, off by default, saved, and unavailable while phone orders are off.
  it('saves accepting orders ahead while closed', async () => {
    const { puts } = settingsApi(view({}, { ...restaurant, ordering }))
    await openSettings()

    const ahead = screen.getByLabelText('Accept orders ahead while closed')
    expect(ahead).not.toBeChecked()
    expect(ahead).toHaveAccessibleDescription(/the earliest pickup is your opening time plus the preparation time/)
    await userEvent.click(screen.getByLabelText('Take orders by phone'))
    expect(ahead).toBeDisabled() // no orders ahead while phone orders are off
    await userEvent.click(screen.getByLabelText('Take orders by phone'))
    await userEvent.click(ahead)
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(puts).ordering).toEqual({ ...ordering, acceptOrdersAhead: true })
  })

  it('reads settings saved before the switch existed as off', async () => {
    const older: Partial<typeof ordering> = { ...ordering }
    delete older.acceptOrdersAhead
    const { puts } = settingsApi(view({}, { ...restaurant, ordering: older as typeof ordering }))
    await openSettings()

    expect(screen.getByLabelText('Accept orders ahead while closed')).not.toBeChecked()
    await userEvent.type(screen.getByLabelText('Business name'), ' LLC')
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(puts).ordering).toEqual(ordering) // sent as off, never left out
  })

  it('starts a restaurant without settings from the defaults and sends them with any save', async () => {
    const { puts } = settingsApi(view({}, { ...restaurant, ordering: null }))
    await openSettings()

    expect(screen.getByLabelText('Tax rate')).toHaveValue('0')
    await userEvent.type(screen.getByLabelText('Business name'), ' LLC')
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(puts).ordering).toEqual({ ...ordering, taxRateBasisPoints: 0 })
  })

  it('shows the server message for a value it refuses, at the field', async () => {
    settingsApi(view({}, { ...restaurant, ordering }), () =>
      HttpResponse.json(
        { title: 'Some settings are not valid. Nothing was saved.', errors: { 'ordering.taxRateBasisPoints': ['The tax rate must be from 0% to 20%.'] } },
        { status: 400 },
      ),
    )
    await openSettings()

    await userEvent.clear(screen.getByLabelText('Tax rate'))
    await userEvent.type(screen.getByLabelText('Tax rate'), 'lots')
    await save()

    const summary = await screen.findByRole('alert')
    await userEvent.click(within(summary).getByRole('link', { name: 'The tax rate must be from 0% to 20%.' }))
    expect(screen.getByLabelText('Tax rate')).toHaveFocus()
    expect(screen.getByLabelText('Tax rate')).toHaveAttribute('aria-invalid', 'true')
  })

  it('never sends ordering for home services', async () => {
    const { puts } = settingsApi()
    await openSettings()

    await userEvent.type(screen.getByLabelText('Business name'), ' LLC')
    await save()

    await screen.findByText('Settings saved. Changes apply from the next call.')
    expect(lastPut(puts)).not.toHaveProperty('ordering')
  })
})

