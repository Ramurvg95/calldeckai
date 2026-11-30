import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { LiveMenu, Me, Menu, MenuDraft, MenuImportPreview, MenuVersion } from '../api/types.ts'
import { demoBusiness, memberHandlers } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }

const restaurant: Me = { ...demoBusiness, tenantId: 'luigis-pizza', businessName: "Luigi's Pizza", businessType: 'restaurant' }

const menu: Menu = {
  categories: [
    {
      id: 'ct_aaaaaaaaaa',
      name: 'Pizzas',
      items: [
        {
          id: 'it_aaaaaaaaaa',
          name: 'Margherita pizza',
          description: 'Tomato, mozzarella.',
          priceCents: 1200,
          tags: ['vegetarian'],
          available: true,
          availableHours: null,
          choiceGroups: [{ id: 'cg_aaaaaaaaaa', name: 'Size', min: 1, max: 1, options: [{ id: 'op_aaaaaaaaaa', name: 'Small', priceDeltaCents: 0 }, { id: 'op_bbbbbbbbbb', name: 'Large', priceDeltaCents: 600 }] }],
        },
        { id: 'it_bbbbbbbbbb', name: 'Calzone', description: null, priceCents: 1100, tags: [], available: true, availableHours: null, choiceGroups: [] },
      ],
    },
    { id: 'ct_bbbbbbbbbb', name: 'Desserts', items: [{ id: 'it_tttttttttt', name: 'Tiramisu', description: null, priceCents: 700, tags: ['contains_nuts'], available: true, availableHours: null, choiceGroups: [] }] },
  ],
}

const live = (overrides: Partial<LiveMenu> = {}): LiveMenu => ({ version: 3, publishedAtUtc: '2026-11-11T18:00:00Z', publishedBy: 'self', menu, soldOutToday: [], ...overrides })

const draft = (overrides: Partial<MenuDraft> = {}): MenuDraft => ({
  version: 5,
  updatedAtUtc: '2026-11-11T18:00:00Z',
  updatedBy: 'self',
  menu,
  changes: { added: [], changed: [], removed: [], count: 0 },
  published: true,
  liveVersion: 3,
  ...overrides,
})

/** The menu API, recording each change. */
function menuApi(options: { me?: Me; live?: LiveMenu; draft?: MenuDraft; save?: (body: { version: number; menu: Menu }) => Response } = {}) {
  const calls: string[] = []
  const bodies: unknown[] = []
  let current = options.draft ?? draft()
  server.use(
    ...memberHandlers(options.me ?? restaurant),
    http.get('/api/menu', () => HttpResponse.json(options.live ?? live())),
    http.get('/api/menu/draft', () => HttpResponse.json(current)),
    http.put('/api/menu/draft', async ({ request }) => {
      const body = (await request.json()) as { version: number; menu: Menu }
      calls.push(`save ${body.version}`)
      bodies.push(body)
      if (options.save) {
        return options.save(body)
      }
      current = draft({ version: body.version + 1, menu: body.menu, published: false, changes: { added: [], changed: ['it_aaaaaaaaaa'], removed: [], count: 1 } })
      return HttpResponse.json(current)
    }),
    http.post('/api/menu/publish', async ({ request }) => {
      calls.push(`publish ${((await request.json()) as { draftVersion: number }).draftVersion}`)
      return HttpResponse.json(live({ version: 4 }))
    }),
    http.get('/api/menu/versions', () =>
      HttpResponse.json<MenuVersion[]>([
        { version: 3, publishedAtUtc: '2026-11-11T18:00:00Z', publishedBy: 'self' },
        { version: 2, publishedAtUtc: '2026-11-10T18:00:00Z', publishedBy: 'platform' },
      ]),
    ),
    http.post('/api/menu/versions/:v/restore', ({ params }) => {
      calls.push(`restore ${String(params.v)}`)
      current = draft({ version: current.version + 1, published: false, changes: { added: [], changed: ['it_aaaaaaaaaa'], removed: [], count: 1 } })
      return HttpResponse.json(current)
    }),
    http.put('/api/menu/sold-out/:id', async ({ params, request }) => {
      const { soldOut } = (await request.json()) as { soldOut: boolean }
      calls.push(`sold-out ${String(params.id)} ${soldOut}`)
      return HttpResponse.json(live({ soldOutToday: soldOut ? [String(params.id)] : [] }))
    }),
  )
  return { calls, bodies }
}

async function openEditor() {
  renderApp('/menu', signedIn)
  await userEvent.click(await screen.findByRole('tab', { name: 'Edit menu' }))
  return within(await screen.findByRole('region', { name: 'Pizzas' }))
}

// restaurant-menu tasks 3.1 and 3.2: the Menu page (design M5).
describe('menu page', () => {
  it('is in the sidebar of restaurants only', async () => {
    menuApi()
    const first = renderApp('/menu', signedIn)
    expect((await screen.findAllByRole('link', { name: 'Menu' }))[0]).toHaveAttribute('aria-current', 'page')
    first.unmount()

    server.use(...memberHandlers(), http.get('/api/overview', () => HttpResponse.json({ timeZone: null, today: {}, week: { calls: 0 }, perDay: [], followUp: [], recent: [], businessNumber: null })))
    renderApp('/', signedIn)
    await screen.findByRole('heading', { name: 'Overview' })
    expect(screen.queryByRole('link', { name: 'Menu' })).not.toBeInTheDocument()
  })

  it('shows the live menu and what callers can order', async () => {
    menuApi({ live: live({ soldOutToday: ['it_tttttttttt'] }) })
    renderApp('/menu', signedIn)

    expect(await screen.findByText('Callers can order 3 items in 2 categories; 1 sold out today.', { exact: false })).toHaveAttribute('role', 'status')
    expect(screen.getByText('Live: version 3, published Nov 11, 2026, 12:00 PM by you.')).toBeInTheDocument()
    expect(screen.getByText(/Size \(pick exactly 1\): Small, Large \+\$6\.00/)).toBeInTheDocument()
    expect(screen.getByRole('switch', { name: 'Tiramisu sold out today' })).toBeChecked()
  })

  // --- task 3.2: sold out, for staff too (spec "Kitchen marks an item sold out") ---

  it('lets staff mark an item sold out, and nothing else', async () => {
    const api = menuApi({ me: { ...restaurant, role: 'staff' } })
    renderApp('/menu', signedIn)

    await userEvent.click(await screen.findByRole('switch', { name: 'Tiramisu sold out today' }))

    await waitFor(() => expect(screen.getByRole('switch', { name: 'Tiramisu sold out today' })).toBeChecked())
    expect(api.calls).toEqual(['sold-out it_tttttttttt true'])
    expect(screen.queryByRole('tab', { name: 'Edit menu' })).not.toBeInTheDocument()
    expect(screen.getByText(/Only an owner can change the menu/)).toBeInTheDocument()
  })

  // --- task 3.1: editing ---

  it('adds an item with a required size and saves the draft', async () => {
    const api = menuApi()
    const pizzas = await openEditor()

    await userEvent.click(pizzas.getByRole('button', { name: 'Add item' }))
    const editor = within(screen.getByRole('group', { name: 'Editing new item' }))
    await userEvent.type(editor.getByLabelText('Item name'), 'Diavola')
    const price = editor.getByLabelText('Price ($)')
    await userEvent.clear(price)
    await userEvent.type(price, '13.50')
    await userEvent.click(editor.getByRole('checkbox', { name: 'Spicy' }))
    await userEvent.click(editor.getByRole('button', { name: 'Add a choice (size, extras…)' }))
    const size = within(screen.getByRole('group', { name: 'Choice new choice on Diavola' }))
    await userEvent.type(size.getByLabelText('Choice name'), 'Size')
    await userEvent.type(screen.getByLabelText('Size option 1 name'), 'Small')
    await userEvent.click(within(screen.getByRole('group', { name: 'Choice Size on Diavola' })).getByRole('button', { name: 'Add option' }))
    await userEvent.type(screen.getByLabelText('Size option 2 name'), 'Large')
    await userEvent.type(screen.getByLabelText('Size option 2 price change ($)'), '6')
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    await screen.findByText(/Draft saved\. Publish it when it is ready/)
    expect(api.calls).toEqual(['save 5'])
    const saved = (api.bodies[0] as { menu: Menu }).menu.categories[0]!.items[2]!
    expect(saved).toMatchObject({ name: 'Diavola', priceCents: 1350, tags: ['spicy'] })
    expect(saved.id).toMatch(/^it_[a-z2-7]{10}$/)
    expect(saved.choiceGroups).toMatchObject([{ name: 'Size', min: 1, max: 1, options: [{ name: 'Small', priceDeltaCents: 0 }, { name: 'Large', priceDeltaCents: 600 }] }])
    expect(screen.getByText('1 unpublished change.', { exact: false })).toBeInTheDocument()
  })

  // category-choices: a spice level set once on a category, a dish opting out, and nothing on desserts.
  it('adds a spice level to every dish in a category, and lets one dish opt out', async () => {
    const api = menuApi()
    const pizzas = await openEditor()

    const shared = within(pizzas.getByRole('region', { name: 'Choices for every dish in Pizzas' }))
    expect(shared.getByText(/None: callers are not asked anything extra/)).toBeInTheDocument()
    await userEvent.click(shared.getByRole('button', { name: 'Add spice level' }))
    expect(shared.queryByRole('button', { name: 'Add spice level' })).not.toBeInTheDocument()
    expect(within(shared.getByRole('group', { name: 'Choice Spice level on every dish in Pizzas' })).getByText('Required: Pick exactly 1.')).toBeInTheDocument()

    await userEvent.click(pizzas.getByRole('button', { name: 'Edit Calzone' }))
    const calzone = within(screen.getByRole('group', { name: 'Editing Calzone' }))
    const ask = calzone.getByRole('checkbox', { name: "Ask the category's choices (Spice level)" })
    expect(ask).toBeChecked()
    await userEvent.click(ask)
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    await screen.findByText(/Draft saved\. Publish it when it is ready/)
    const saved = (api.bodies[0] as { menu: Menu }).menu
    expect(saved.categories[0]!.choiceGroups).toMatchObject([
      { name: 'Spice level', min: 1, max: 1, options: [{ name: 'Mild' }, { name: 'Medium' }, { name: 'Hot' }, { name: 'Extra hot' }] },
    ])
    expect(saved.categories[0]!.items[1]).toMatchObject({ name: 'Calzone', skipCategoryChoices: true })
    expect(saved.categories[0]!.items[0]!.skipCategoryChoices).toBeUndefined()
    expect(saved.categories[1]!.choiceGroups).toBeUndefined()
  })

  it('shows on the live menu which question a category asks', async () => {
    const spicy: Menu = { categories: [{ ...menu.categories[0]!, choiceGroups: [{ id: 'cg_ssssssssss', name: 'Spice level', min: 1, max: 1, options: [{ id: 'op_ssssssssss', name: 'Mild', priceDeltaCents: 0 }, { id: 'op_tttttttttt', name: 'Hot', priceDeltaCents: 0 }] }] }, menu.categories[1]!] }
    menuApi({ live: live({ menu: spicy }) })
    renderApp('/menu', signedIn)

    expect(await screen.findByText('Asked for every dish: Spice level (Mild, Hot)')).toBeInTheDocument()
    expect(screen.getAllByText(/Asked for every dish/)).toHaveLength(1)
  })

  it("shows the server's problems on the right item", async () => {
    menuApi({
      save: () =>
        HttpResponse.json(
          { title: 'The menu has problems. Nothing was saved.', errors: { 'categories[0].items[1].priceCents': ['The price of \'Calzone\' must be from $0.00 to $10,000.00.'] } },
          { status: 400 },
        ),
    })
    const pizzas = await openEditor()
    await userEvent.click(pizzas.getByRole('button', { name: 'Edit Calzone' }))
    const price = screen.getByLabelText('Price ($)')
    await userEvent.clear(price)
    await userEvent.type(price, '-1')
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    expect(await screen.findByRole('alert')).toHaveTextContent("The menu has 1 problem. Nothing was saved.The price of 'Calzone' must be from $0.00 to $10,000.00.")
    expect(within(screen.getByRole('group', { name: 'Editing Calzone' })).getByText(/The price of 'Calzone'/)).toBeInTheDocument()
  })

  it('says when someone else saved the draft, and loads it', async () => {
    menuApi({ save: () => HttpResponse.json({ title: 'The draft was saved by someone else since it was opened.', current: draft({ version: 6 }) }, { status: 409 }) })
    const pizzas = await openEditor()
    await userEvent.click(pizzas.getByRole('button', { name: 'Remove Calzone' }))
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Someone else saved the draft since you opened it.')
    await userEvent.click(screen.getByRole('button', { name: 'Load the latest draft' }))
    expect(within(screen.getByRole('region', { name: 'Pizzas' })).getByText('Calzone')).toBeInTheDocument()
  })

  it('asks before leaving with unsaved menu changes', async () => {
    menuApi()
    server.use(http.get('/api/settings', () => new HttpResponse(null, { status: 500 })))
    const pizzas = await openEditor()
    await userEvent.click(pizzas.getByRole('button', { name: 'Remove Calzone' }))

    await userEvent.click(screen.getAllByRole('link', { name: 'Settings' })[0]!)

    expect(await screen.findByRole('alertdialog', { name: 'Leave without saving the draft?' })).toBeInTheDocument()
  })

  it('adds, renames and orders categories', async () => {
    const api = menuApi()
    await openEditor()
    const categories = within(screen.getByRole('region', { name: 'Categories' }))

    await userEvent.type(categories.getByLabelText('New category name'), 'Drinks')
    await userEvent.click(categories.getByRole('button', { name: 'Add' }))
    await userEvent.click(categories.getByRole('button', { name: 'Rename Desserts' }))
    const rename = categories.getByLabelText('New name for Desserts')
    await userEvent.clear(rename)
    await userEvent.type(rename, 'Sweets')
    await userEvent.click(categories.getByRole('button', { name: 'Save' }))
    await userEvent.click(categories.getByRole('button', { name: 'Move Sweets up' }))
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    await waitFor(() => expect(api.calls).toEqual(['save 5']))
    expect((api.bodies[0] as { menu: Menu }).menu.categories.map((c) => c.name)).toEqual(['Sweets', 'Pizzas', 'Drinks'])
  })

  // --- task 3.2: publish, versions, import ---

  it('publishes after showing what changes', async () => {
    const api = menuApi({ draft: draft({ published: false, changes: { added: ['it_tttttttttt'], changed: ['it_aaaaaaaaaa'], removed: [], count: 2 } }) })
    await openEditor()

    await userEvent.click(screen.getByRole('button', { name: 'Publish' }))
    const panel = within(screen.getByRole('region', { name: 'Publish the menu' }))
    expect(panel.getByText('Added: Tiramisu')).toBeInTheDocument()
    expect(panel.getByText('Changed: Margherita pizza')).toBeInTheDocument()
    await userEvent.click(panel.getByRole('button', { name: 'Publish now' }))

    expect(await screen.findByText(/Live: version 4/)).toBeInTheDocument()
    expect(api.calls).toEqual(['publish 5'])
  })

  it('cannot publish a draft that is already live', async () => {
    menuApi()
    await openEditor()

    expect(screen.getByRole('button', { name: 'Publish' })).toBeDisabled()
    expect(screen.getByText(/It is what callers see now/)).toBeInTheDocument()
  })

  it('restores an older version to the draft', async () => {
    const api = menuApi()
    await openEditor()

    await userEvent.click(screen.getByRole('button', { name: 'Versions' }))
    const versions = within(await screen.findByRole('region', { name: 'Published versions' }))
    expect(await versions.findByText(/by Dispatch AI/)).toBeInTheDocument()
    await userEvent.click(versions.getByRole('button', { name: 'Restore to the draft' }))

    expect(await screen.findByText('Version 2 is in the draft. Publish it to make it live again.')).toBeInTheDocument()
    expect(api.calls).toEqual(['restore 2'])
  })

  it('uploads a file: problems by line first, then accepted into the draft', async () => {
    menuApi()
    const imports: unknown[] = []
    let accepted = false
    server.use(
      http.post('/api/menu/import', async ({ request }) => {
        const body = (await request.json()) as { csv: string; mode: string; accept: boolean }
        imports.push(body)
        if (body.csv.includes('twelve')) {
          return HttpResponse.json<MenuImportPreview>({ menu, categories: 0, items: 0, errors: [{ row: 3, message: "Price 'twelve' is not an amount such as 12.50." }] })
        }
        if (body.accept) {
          accepted = true
          return HttpResponse.json(draft({ version: 6, published: false, changes: { added: ['it_tttttttttt'], changed: [], removed: [], count: 1 } }))
        }
        return HttpResponse.json<MenuImportPreview>({ menu, categories: 2, items: 3, errors: [] })
      }),
    )
    await openEditor()
    await userEvent.click(screen.getByRole('button', { name: 'Upload menu file' }))
    const upload = within(screen.getByRole('region', { name: 'Upload a menu file' }))

    await userEvent.click(upload.getByText('Paste a spreadsheet instead'))
    fireEvent.change(upload.getByLabelText('Paste the rows here, with the header row first'), { target: { value: 'Category,Item,Price\nPizzas,A,12\nPizzas,B,twelve\n' } })
    await userEvent.click(upload.getByRole('button', { name: 'Check the file' }))
    expect(await upload.findByText("Line 3: Price 'twelve' is not an amount such as 12.50.")).toBeInTheDocument()
    expect(upload.queryByRole('button', { name: 'Accept into the draft' })).not.toBeInTheDocument()

    const file = new File(['Category,Item,Price\nPizzas,A,12\n'], 'menu.csv', { type: 'text/csv' })
    await userEvent.upload(upload.getByLabelText(/Choose your menu file/), file)
    expect(upload.getByText('menu.csv')).toBeInTheDocument()
    await userEvent.click(upload.getByRole('radio', { name: 'Add to the draft' }))
    await userEvent.click(upload.getByRole('button', { name: 'Check the file' }))
    expect(await upload.findByText('Ready: 3 items in 2 categories. Accept to put them in the draft.')).toBeInTheDocument()
    await userEvent.click(upload.getByRole('button', { name: 'Accept into the draft' }))

    expect(await screen.findByText(/Imported into the draft: 3 items/)).toBeInTheDocument()
    expect(accepted).toBe(true)
    expect(imports.at(-1)).toMatchObject({ csv: 'Category,Item,Price\nPizzas,A,12\n', mode: 'add', accept: true, draftVersion: 5 })
  })

  // menu-photo-import task 1.1: a drop-or-choose area, the chosen file shown with Remove, plain words for other files.
  it('takes a dropped spreadsheet, shows it, and removes it', async () => {
    const imports: unknown[] = []
    menuApi()
    server.use(
      http.post('/api/menu/import', async ({ request }) => {
        imports.push(await request.json())
        return HttpResponse.json<MenuImportPreview>({ menu, categories: 1, items: 1, errors: [] })
      }),
    )
    await openEditor()
    await userEvent.click(screen.getByRole('button', { name: 'Upload menu file' }))
    const upload = within(screen.getByRole('region', { name: 'Upload a menu file' }))
    expect(upload.getByRole('button', { name: 'Check the file' })).toBeDisabled()

    const file = new File(['Category,Item,Price\nPizzas,A,12\n'], 'dinner.csv', { type: 'text/csv' })
    fireEvent.drop(upload.getByText('Choose your menu file').closest('label')!, { dataTransfer: { files: [file] } })

    expect(await upload.findByText('dinner.csv')).toBeInTheDocument()
    await userEvent.click(upload.getByRole('button', { name: 'Check the file' }))
    expect(await upload.findByText('Ready: 1 items in 1 categories. Accept to put them in the draft.')).toBeInTheDocument()
    expect(imports).toEqual([{ csv: 'Category,Item,Price\nPizzas,A,12\n', mode: 'replace', accept: false, draftVersion: 5 }])

    await userEvent.click(upload.getByRole('button', { name: 'Remove dinner.csv' }))
    expect(upload.queryByText('dinner.csv')).not.toBeInTheDocument()
    expect(upload.getByText('Choose your menu file')).toBeInTheDocument()
    expect(upload.getByRole('button', { name: 'Check the file' })).toBeDisabled()
  })

  it.each([
    ['menu.jpg', 'image/jpeg', 'Photos and PDFs of a menu cannot be read here yet.'],
    ['menu.pdf', 'application/pdf', 'Photos and PDFs of a menu cannot be read here yet.'],
    ['menu.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', 'Excel files cannot be read directly.'],
    ['notes.txt', 'text/plain', 'This file is not a CSV spreadsheet.'],
  ])('explains what to do with %s instead of reading it', async (name, type, message) => {
    const imports: unknown[] = []
    menuApi()
    server.use(
      http.post('/api/menu/import', async ({ request }) => {
        imports.push(await request.json())
        return HttpResponse.json<MenuImportPreview>({ menu, categories: 1, items: 1, errors: [] })
      }),
    )
    await openEditor()
    await userEvent.click(screen.getByRole('button', { name: 'Upload menu file' }))
    const upload = within(screen.getByRole('region', { name: 'Upload a menu file' }))

    fireEvent.drop(upload.getByText('Choose your menu file').closest('label')!, { dataTransfer: { files: [new File(['x'], name, { type })] } })

    expect(await upload.findByRole('alert')).toHaveTextContent(message)
    expect(upload.queryByText(name)).not.toBeInTheDocument()
    expect(upload.getByRole('button', { name: 'Check the file' })).toBeDisabled()
    expect(imports).toEqual([])
  })

  it('links to the menu from Settings for restaurants', async () => {
    server.use(
      ...memberHandlers(restaurant),
      http.get('/api/settings', () => new HttpResponse(null, { status: 500 })),
    )
    renderApp('/settings', signedIn)

    expect(await screen.findByRole('link', { name: 'Open the menu' })).toHaveAttribute('href', '/menu')
  })
})
