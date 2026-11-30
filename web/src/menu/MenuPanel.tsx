import { useCallback, useEffect, useId, useState, type ReactNode } from 'react'
import { useBlocker } from 'react-router'
import { ApiError, UnauthorizedError, type MenuApi } from '../api/client.ts'
import type { ChoiceGroup, LiveMenu, Menu, MenuCategory, MenuDraft, MenuImportMode, MenuImportPreview, MenuItem, MenuVersion, SavedBy } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { StatusPill } from '../components/StatusPill.tsx'
import { formatLocalDateTime } from '../format.ts'
import { emptyGroup, emptyItem, fileKind, groupRule, itemCount, itemsOf, menuTags, money, newId, parsePrice, placeMenuErrors, priceText, sameMenu, spiceGroup } from './menu.ts'

type Tab = 'live' | 'edit'

const by: Record<Exclude<SavedBy, null>, string> = { self: 'you', other: 'another member', platform: 'Dispatch AI' }

function savedText(verb: string, at: string | null, who: SavedBy, timeZone: string | null): string {
  return at ? `${verb} ${formatLocalDateTime(at, timeZone)}${who ? ` by ${by[who]}` : ''}` : ''
}

/**
 * A restaurant's menu (restaurant-menu design M5): the live menu with today's sold-out switches for every member, and,
 * with `canEdit`, the draft editor, the file upload, publishing and versions. Used by the Menu page and the admin area.
 */
export function MenuPanel({ api, canEdit, timeZone }: { api: MenuApi; canEdit: boolean; timeZone: string | null }) {
  const [tab, setTab] = useState<Tab>('live')
  const [live, setLive] = useState<LiveMenu | null>(null)
  const [failed, setFailed] = useState(false)
  const [attempt, setAttempt] = useState(0)
  const tabsId = useId()

  useEffect(() => {
    const controller = new AbortController()
    api.live({ signal: controller.signal }).then(setLive, (failure: unknown) => {
      if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
        setFailed(true)
      }
    })
    return () => controller.abort()
  }, [api, attempt])

  const reload = useCallback(() => setAttempt((n) => n + 1), [])

  if (failed) {
    return (
      <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
        <p className="text-safety-fg">The menu could not be loaded.</p>
        <Button
          onClick={() => {
            setFailed(false)
            reload()
          }}
        >
          Try again
        </Button>
      </div>
    )
  }

  if (!live) {
    return <Skeleton label="Loading the menu…" lines={6} />
  }

  const items = itemCount(live.menu)
  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-slate-600">
          {live.version === null
            ? 'Not published yet: callers cannot order until the menu is published.'
            : `Live: version ${live.version}, ${savedText('published', live.publishedAtUtc, live.publishedBy, timeZone)}.`}
        </p>
        {canEdit && (
          <div role="tablist" aria-label="Menu" className="flex gap-1 rounded-lg bg-slate-100 p-1">
            {(
              [
                ['live', 'Live menu'],
                ['edit', 'Edit menu'],
              ] as const
            ).map(([id, label]) => (
              <button
                key={id}
                type="button"
                role="tab"
                id={`${tabsId}-${id}`}
                aria-selected={tab === id}
                aria-controls={`${tabsId}-panel`}
                onClick={() => setTab(id)}
                className={`rounded-md px-3 py-1.5 text-sm font-medium ${tab === id ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-600 hover:text-slate-900'}`}
              >
                {label}
              </button>
            ))}
          </div>
        )}
      </div>

      <div id={`${tabsId}-panel`} role={canEdit ? 'tabpanel' : undefined} aria-labelledby={canEdit ? `${tabsId}-${tab}` : undefined}>
        {tab === 'live' || !canEdit ? (
          <LiveView live={live} api={api} items={items} onChanged={setLive} />
        ) : (
          <DraftEditor api={api} timeZone={timeZone} onPublished={(next) => {
            setLive(next)
            setTab('live')
          }} />
        )}
      </div>
    </div>
  )
}

// --- the live menu and sold-out switches ---

function LiveView({ live, api, items, onChanged }: { live: LiveMenu; api: MenuApi; items: number; onChanged: (live: LiveMenu) => void }) {
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const soldOut = new Set(live.soldOutToday)

  async function toggle(item: MenuItem) {
    setBusy(item.id)
    setError(null)
    try {
      onChanged(await api.setSoldOut(item.id, !soldOut.has(item.id)))
    } catch (failure: unknown) {
      if (!(failure instanceof UnauthorizedError)) {
        setError(`${item.name} could not be changed. Try again.`)
      }
    } finally {
      setBusy(null)
    }
  }

  if (items === 0) {
    return (
      <div className="rounded-xl border border-dashed border-slate-300 bg-white px-6 py-10 text-center">
        <p className="font-medium text-slate-900">No live menu yet.</p>
        <p className="mt-1 text-sm text-slate-600">An owner adds the menu under Edit menu (or uploads a file) and publishes it.</p>
      </div>
    )
  }

  return (
    <div className="space-y-4">
      <p role="status" className="flex items-center gap-2 rounded-xl border border-info-border bg-info-bg px-4 py-3 text-sm text-info-fg">
        <Icon name="phone" className="h-4 w-4" />
        Callers can order {items} {items === 1 ? 'item' : 'items'} in {live.menu.categories.length}{' '}
        {live.menu.categories.length === 1 ? 'category' : 'categories'}
        {soldOut.size > 0 ? `; ${soldOut.size} sold out today.` : '.'}
      </p>
      {error && (
        <p role="alert" className="text-sm text-safety-fg">
          {error}
        </p>
      )}
      {live.menu.categories.map((category) => (
        <Card key={category.id} title={category.name} padded={false}>
          {(category.choiceGroups ?? []).length > 0 && (
            <p className="border-b border-slate-100 bg-slate-50/60 px-5 py-2 text-xs text-slate-600">
              Asked for every dish: {(category.choiceGroups ?? []).map((g) => `${g.name} (${g.options.map((o) => o.name).join(', ')})`).join('; ')}
            </p>
          )}
          <ul className="divide-y divide-slate-100">
            {category.items.map((item) => {
              const out = soldOut.has(item.id)
              return (
                <li key={item.id} className="flex flex-wrap items-start justify-between gap-3 px-5 py-3">
                  <div className="min-w-0">
                    <p className={`text-sm font-medium ${out ? 'text-slate-400 line-through' : 'text-slate-900'}`}>
                      {item.name} <span className="font-normal text-slate-600">{money(item.priceCents)}</span>
                    </p>
                    {item.description && <p className="text-xs text-slate-500">{item.description}</p>}
                    {item.choiceGroups.map((g) => (
                      <p key={g.id} className="text-xs text-slate-500">
                        {g.name} ({groupRule(g).toLowerCase()}): {g.options.map((o) => (o.priceDeltaCents ? `${o.name} ${money(o.priceDeltaCents, true)}` : o.name)).join(', ')}
                      </p>
                    ))}
                    <TagList tags={item.tags} />
                  </div>
                  <label className="flex shrink-0 items-center gap-2 text-sm text-slate-700">
                    <input
                      type="checkbox"
                      role="switch"
                      checked={out}
                      disabled={busy === item.id}
                      onChange={() => void toggle(item)}
                      aria-label={`${item.name} sold out today`}
                      className="h-4 w-4 rounded border-slate-300 text-urgent-fg"
                    />
                    Sold out today
                  </label>
                </li>
              )
            })}
          </ul>
        </Card>
      ))}
      <p className="text-xs text-slate-500">Sold-out marks clear themselves at midnight in the restaurant&apos;s time zone. Anyone on the team can set them.</p>
    </div>
  )
}

function TagList({ tags }: { tags: string[] }) {
  if (tags.length === 0) {
    return null
  }
  return (
    <p className="mt-1 flex flex-wrap gap-1">
      {tags.map((t) => (
        <StatusPill key={t} tone="neutral" label={menuTags.find(([id]) => id === t)?.[1] ?? t} />
      ))}
    </p>
  )
}

// --- the draft editor ---

type Problem = { tone: 'error' | 'success'; text: ReactNode }

function DraftEditor({ api, timeZone, onPublished }: { api: MenuApi; timeZone: string | null; onPublished: (live: LiveMenu) => void }) {
  const [draft, setDraft] = useState<MenuDraft | null>(null)
  const [menu, setMenu] = useState<Menu | null>(null)
  const [selected, setSelected] = useState<string | null>(null)
  const [editing, setEditing] = useState<string | null>(null)
  const [errors, setErrors] = useState<{ byItem: Map<string, string[]>; other: string[] } | null>(null)
  const [notice, setNotice] = useState<Problem | null>(null)
  const [conflict, setConflict] = useState<MenuDraft | null>(null)
  const [busy, setBusy] = useState(false)
  const [panel, setPanel] = useState<'none' | 'publish' | 'versions' | 'import'>('none')
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    api.draft({ signal: controller.signal }).then(
      (loaded) => {
        setDraft(loaded)
        setMenu(loaded.menu)
        setSelected((current) => current ?? loaded.menu.categories[0]?.id ?? null)
      },
      () => undefined,
    )
    return () => controller.abort()
  }, [api, attempt])

  const dirty = draft !== null && menu !== null && !sameMenu(draft.menu, menu)
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && currentLocation.pathname !== nextLocation.pathname)
  useEffect(() => {
    if (!dirty) {
      return
    }
    const warn = (event: BeforeUnloadEvent) => event.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  if (!draft || !menu) {
    return <Skeleton label="Loading the draft…" lines={6} />
  }

  const category = menu.categories.find((c) => c.id === selected) ?? null

  function adopt(next: MenuDraft) {
    setDraft(next)
    setMenu(next.menu)
    setErrors(null)
    setConflict(null)
    if (!next.menu.categories.some((c) => c.id === selected)) {
      setSelected(next.menu.categories[0]?.id ?? null)
    }
  }

  function edit(change: (m: Menu) => Menu) {
    setMenu((m) => (m ? change(m) : m))
    setNotice(null)
  }

  function editCategory(id: string, change: (c: MenuCategory) => MenuCategory) {
    edit((m) => ({ categories: m.categories.map((c) => (c.id === id ? change(c) : c)) }))
  }

  async function save() {
    if (!menu || !draft) {
      return
    }
    setBusy(true)
    setNotice(null)
    try {
      adopt(await api.saveDraft(draft.version, menu))
      setNotice({ tone: 'success', text: 'Draft saved. Publish it when it is ready: callers still order from the live menu.' })
    } catch (failure: unknown) {
      if (failure instanceof ApiError && failure.status === 400) {
        const placed = placeMenuErrors((failure.problem as { errors?: Record<string, string[]> } | null)?.errors ?? {}, menu)
        setErrors(placed.byItem.size + placed.other.length > 0 ? placed : { byItem: new Map(), other: [failure.message] })
      } else if (failure instanceof ApiError && failure.status === 409) {
        setConflict((failure.problem as { current?: MenuDraft } | null)?.current ?? null)
      } else if (!(failure instanceof UnauthorizedError)) {
        setNotice({ tone: 'error', text: 'The draft could not be saved. Check your connection and try again.' })
      }
    } finally {
      setBusy(false)
    }
  }

  const errorCount = errors ? [...errors.byItem.values()].reduce((n, m) => n + m.length, 0) + errors.other.length : 0

  return (
    <div className="space-y-5 pb-24">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-slate-600">
          {draft.version === 0 ? 'No draft yet.' : `Draft ${savedText('saved', draft.updatedAtUtc, draft.updatedBy, timeZone)}.`}{' '}
          {draft.published ? 'It is what callers see now.' : draft.changes.count > 0 ? `${draft.changes.count} unpublished ${draft.changes.count === 1 ? 'change' : 'changes'}.` : ''}
        </p>
        <div className="flex flex-wrap gap-2">
          <Button onClick={() => setPanel(panel === 'import' ? 'none' : 'import')} disabled={dirty}>
            <Icon name="filter" className="h-4 w-4" />
            Upload menu file
          </Button>
          <Button onClick={() => setPanel(panel === 'versions' ? 'none' : 'versions')} disabled={dirty}>
            Versions
          </Button>
          <Button variant="primary" onClick={() => setPanel('publish')} disabled={dirty || draft.published || draft.version === 0}>
            Publish
          </Button>
        </div>
      </div>

      {dirty && <p className="text-xs text-slate-500">Save the draft first to upload a file, see versions or publish.</p>}

      {notice && (
        <p
          role={notice.tone === 'error' ? 'alert' : 'status'}
          className={`rounded-xl border px-4 py-3 text-sm ${notice.tone === 'error' ? 'border-safety-border bg-safety-bg text-safety-fg' : 'border-success-border bg-success-bg text-success-fg'}`}
        >
          {notice.text}
        </p>
      )}

      {conflict && (
        <div role="alert" className="space-y-3 rounded-xl border border-urgent-border bg-urgent-bg p-5 text-sm text-urgent-fg">
          <p className="font-medium">Someone else saved the draft since you opened it. Your changes were not saved.</p>
          <Button variant="primary" onClick={() => adopt(conflict)}>
            Load the latest draft
          </Button>
        </div>
      )}

      {errors && errorCount > 0 && (
        <div role="alert" className="rounded-xl border border-safety-border bg-safety-bg p-5 text-sm text-safety-fg">
          <h3 className="font-semibold">
            The menu has {errorCount} {errorCount === 1 ? 'problem' : 'problems'}. Nothing was saved.
          </h3>
          <ul className="mt-2 list-disc space-y-1 pl-5">
            {[...errors.other, ...[...errors.byItem.values()].flat()].map((m, i) => (
              <li key={i}>{m}</li>
            ))}
          </ul>
        </div>
      )}

      {panel === 'import' && (
        <ImportPanel
          api={api}
          draftVersion={draft.version}
          onClose={() => setPanel('none')}
          onImported={(next) => {
            adopt(next)
            setPanel('none')
            setNotice({ tone: 'success', text: `Imported into the draft: ${itemCount(next.menu)} items. Check it, then publish.` })
          }}
        />
      )}
      {panel === 'versions' && (
        <VersionsPanel
          api={api}
          draftVersion={draft.version}
          timeZone={timeZone}
          onClose={() => setPanel('none')}
          onRestored={(next, version) => {
            adopt(next)
            setPanel('none')
            setNotice({ tone: 'success', text: `Version ${version} is in the draft. Publish it to make it live again.` })
          }}
        />
      )}
      {panel === 'publish' && (
        <PublishPanel
          api={api}
          draft={draft}
          onClose={() => setPanel('none')}
          onConflict={(message) => {
            setPanel('none')
            setNotice({ tone: 'error', text: message })
            setAttempt((n) => n + 1)
          }}
          onInvalid={(placed) => {
            setPanel('none')
            setErrors(placed)
          }}
          onPublished={onPublished}
        />
      )}

      <div className="grid gap-5 lg:grid-cols-[16rem_1fr]">
        <CategoryList
          menu={menu}
          selected={selected}
          onSelect={(id) => {
            setSelected(id)
            setEditing(null)
          }}
          onChange={edit}
        />
        {category ? (
          <Card title={category.name || 'Unnamed category'} padded={false} actions={<Button onClick={() => {
            const item = emptyItem()
            editCategory(category.id, (c) => ({ ...c, items: [...c.items, item] }))
            setEditing(item.id)
          }}>Add item</Button>}>
            <CategoryChoices
              category={category}
              onChange={(groups) => editCategory(category.id, (c) => ({ ...c, choiceGroups: groups }))}
            />
            {category.items.length === 0 ? (
              <p className="px-5 py-6 text-sm text-slate-600">No items in this category yet.</p>
            ) : (
              <ul className="divide-y divide-slate-100">
                {category.items.map((item, index) => (
                  <li key={item.id} className="px-5 py-3">
                    {editing === item.id ? (
                      <ItemEditor
                        item={item}
                        categoryChoices={(category.choiceGroups ?? []).map((g) => g.name || 'unnamed choice')}
                        errors={errors?.byItem.get(item.id)}
                        onChange={(next) => editCategory(category.id, (c) => ({ ...c, items: c.items.map((i) => (i.id === item.id ? next : i)) }))}
                        onDone={() => setEditing(null)}
                      />
                    ) : (
                      <ItemRow
                        item={item}
                        problems={errors?.byItem.get(item.id)?.length ?? 0}
                        first={index === 0}
                        last={index === category.items.length - 1}
                        onEdit={() => setEditing(item.id)}
                        onMove={(delta) =>
                          editCategory(category.id, (c) => {
                            const items = [...c.items]
                            const [moved] = items.splice(index, 1)
                            items.splice(index + delta, 0, moved!)
                            return { ...c, items }
                          })
                        }
                        onRemove={() => editCategory(category.id, (c) => ({ ...c, items: c.items.filter((i) => i.id !== item.id) }))}
                      />
                    )}
                  </li>
                ))}
              </ul>
            )}
          </Card>
        ) : (
          <div className="rounded-xl border border-dashed border-slate-300 bg-white px-6 py-10 text-center text-sm text-slate-600">
            Add a category to start, for example &quot;Biryanis&quot; or &quot;Drinks&quot;, or upload a menu file.
          </div>
        )}
      </div>

      {dirty && (
        <div className="sticky bottom-4 z-10 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white/95 px-5 py-3 shadow-lg backdrop-blur">
          <p className="text-sm font-medium text-slate-800">You have unsaved changes to the draft.</p>
          <div className="flex gap-2">
            <Button
              disabled={busy}
              onClick={() => {
                setMenu(draft.menu)
                setErrors(null)
                setEditing(null)
              }}
            >
              Discard
            </Button>
            <Button variant="primary" disabled={busy} onClick={() => void save()}>
              {busy ? 'Saving…' : 'Save draft'}
            </Button>
          </div>
        </div>
      )}

      {blocker.state === 'blocked' && (
        <div className="fixed inset-0 z-30 flex items-center justify-center bg-slate-900/40 p-4">
          <div role="alertdialog" aria-modal="true" aria-label="Leave without saving the draft?" className="w-full max-w-sm space-y-4 rounded-xl bg-white p-6 shadow-xl">
            <h2 className="text-base font-semibold text-slate-900">Leave without saving the draft?</h2>
            <p className="text-sm text-slate-600">Your changes to the menu will be lost.</p>
            <div className="flex justify-end gap-2">
              <Button variant="primary" autoFocus onClick={() => blocker.reset()}>
                Stay
              </Button>
              <Button onClick={() => blocker.proceed()}>Leave</Button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

function CategoryList({ menu, selected, onSelect, onChange }: { menu: Menu; selected: string | null; onSelect: (id: string) => void; onChange: (change: (m: Menu) => Menu) => void }) {
  const nameId = useId()
  const [name, setName] = useState('')
  const [renaming, setRenaming] = useState<{ id: string; text: string } | null>(null)
  const move = (index: number, delta: number) =>
    onChange((m) => {
      const categories = [...m.categories]
      const [moved] = categories.splice(index, 1)
      categories.splice(index + delta, 0, moved!)
      return { categories }
    })

  return (
    <Card title="Categories" padded={false}>
      <ul className="divide-y divide-slate-100">
        {menu.categories.map((c, index) => (
          <li key={c.id} className={`flex items-center gap-1 px-3 py-2 ${c.id === selected ? 'bg-brand-50' : ''}`}>
            {renaming?.id === c.id ? (
              <form
                className="flex min-w-0 flex-1 gap-1"
                onSubmit={(e) => {
                  e.preventDefault()
                  const text = renaming.text.trim()
                  if (text) {
                    onChange((m) => ({ categories: m.categories.map((x) => (x.id === c.id ? { ...x, name: text } : x)) }))
                  }
                  setRenaming(null)
                }}
              >
                <input
                  aria-label={`New name for ${c.name}`}
                  autoFocus
                  value={renaming.text}
                  onChange={(e) => setRenaming({ id: c.id, text: e.target.value })}
                  className="min-w-0 flex-1 rounded border border-slate-300 px-2 py-1 text-sm"
                />
                <Button type="submit">Save</Button>
              </form>
            ) : (
              <button type="button" onClick={() => onSelect(c.id)} aria-current={c.id === selected ? 'true' : undefined} className="min-w-0 flex-1 truncate text-left text-sm font-medium text-slate-800">
                {c.name || 'Unnamed category'} <span className="font-normal text-slate-500">({c.items.length})</span>
              </button>
            )}
            <IconButton label={`Move ${c.name} up`} icon="chevronLeft" rotate disabled={index === 0} onClick={() => move(index, -1)} />
            <IconButton label={`Move ${c.name} down`} icon="chevronRight" rotate disabled={index === menu.categories.length - 1} onClick={() => move(index, 1)} />
            <IconButton label={`Rename ${c.name}`} icon="message" onClick={() => setRenaming({ id: c.id, text: c.name })} />
            <IconButton label={`Remove ${c.name}`} icon="close" onClick={() => onChange((m) => ({ categories: m.categories.filter((x) => x.id !== c.id) }))} />
          </li>
        ))}
      </ul>
      <form
        className="flex gap-2 border-t border-slate-100 p-3"
        onSubmit={(e) => {
          e.preventDefault()
          if (name.trim()) {
            const category = { id: newId('ct'), name: name.trim(), items: [] }
            onChange((m) => ({ categories: [...m.categories, category] }))
            onSelect(category.id)
            setName('')
          }
        }}
      >
        <label htmlFor={nameId} className="sr-only">
          New category name
        </label>
        <input id={nameId} value={name} onChange={(e) => setName(e.target.value)} placeholder="New category" className="min-w-0 flex-1 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
        <Button type="submit">Add</Button>
      </form>
    </Card>
  )
}

function IconButton({ label, icon, onClick, disabled = false, rotate = false }: { label: string; icon: 'chevronLeft' | 'chevronRight' | 'close' | 'message'; onClick: () => void; disabled?: boolean; rotate?: boolean }) {
  return (
    <button type="button" aria-label={label} title={label} disabled={disabled} onClick={onClick} className="rounded p-1 text-slate-500 hover:bg-slate-100 hover:text-slate-800 disabled:opacity-30">
      <Icon name={icon} className={`h-4 w-4 ${rotate ? 'rotate-90' : ''}`} />
    </button>
  )
}

function ItemRow({ item, problems, first, last, onEdit, onMove, onRemove }: { item: MenuItem; problems: number; first: boolean; last: boolean; onEdit: () => void; onMove: (delta: number) => void; onRemove: () => void }) {
  const name = item.name || 'Unnamed item'
  return (
    <div className="flex flex-wrap items-center justify-between gap-3">
      <div className="min-w-0">
        <p className="text-sm font-medium text-slate-900">
          {name} <span className="font-normal text-slate-600">{money(item.priceCents)}</span>
          {!item.available && <span className="ml-2 text-xs text-slate-500">(not offered)</span>}
        </p>
        <p className="text-xs text-slate-500">{item.choiceGroups.length === 0 ? 'No choices' : item.choiceGroups.map((g) => g.name || 'Unnamed group').join(' · ')}</p>
        {problems > 0 && <p className="text-xs font-medium text-safety-fg">{problems === 1 ? '1 problem' : `${problems} problems`}: open it to fix</p>}
      </div>
      <div className="flex items-center gap-1">
        <IconButton label={`Move ${name} up`} icon="chevronLeft" rotate disabled={first} onClick={() => onMove(-1)} />
        <IconButton label={`Move ${name} down`} icon="chevronRight" rotate disabled={last} onClick={() => onMove(1)} />
        <Button variant="ghost" onClick={onEdit} aria-label={`Edit ${name}`}>
          Edit
        </Button>
        <Button variant="ghost" onClick={onRemove} aria-label={`Remove ${name}`}>
          Remove
        </Button>
      </div>
    </div>
  )
}

/**
 * category-choices: choices asked for every dish in the category, such as a spice level; dishes added later get them
 * too. Desserts and drinks simply have none.
 */
function CategoryChoices({ category, onChange }: { category: MenuCategory; onChange: (groups: ChoiceGroup[]) => void }) {
  const groups = category.choiceGroups ?? []
  const name = category.name || 'this category'
  const hasSpice = groups.some((g) => g.name.trim().toLowerCase() === 'spice level')
  return (
    <section aria-label={`Choices for every dish in ${name}`} className="space-y-3 border-b border-slate-100 bg-slate-50/60 px-5 py-4">
      <div>
        <p className="text-sm font-medium text-slate-800">Choices for every dish in this category</p>
        <p className="text-xs text-slate-600">
          {groups.length === 0
            ? 'None: callers are not asked anything extra for these dishes.'
            : 'The assistant asks these for each dish here, including dishes you add later. A dish can opt out in its own settings.'}
        </p>
      </div>
      {groups.map((group) => (
        <GroupEditor
          key={group.id}
          item={`every dish in ${name}`}
          group={group}
          onChange={(change) => onChange(groups.map((g) => (g.id === group.id ? change(g) : g)))}
          onRemove={() => onChange(groups.filter((g) => g.id !== group.id))}
        />
      ))}
      <div className="flex flex-wrap gap-2">
        {!hasSpice && <Button onClick={() => onChange([...groups, spiceGroup()])}>Add spice level</Button>}
        <Button variant="ghost" onClick={() => onChange([...groups, emptyGroup()])}>
          Add another choice
        </Button>
      </div>
    </section>
  )
}

function ItemEditor({ item, categoryChoices, errors, onChange, onDone }: { item: MenuItem; categoryChoices: string[]; errors: string[] | undefined; onChange: (item: MenuItem) => void; onDone: () => void }) {
  const ids = { name: useId(), description: useId(), price: useId() }
  const [price, setPrice] = useState(priceText(item.priceCents))
  const priceValid = parsePrice(price) !== null
  const input = 'mt-1 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm focus:border-brand-600'
  const setGroup = (id: string, change: (g: ChoiceGroup) => ChoiceGroup) => onChange({ ...item, choiceGroups: item.choiceGroups.map((g) => (g.id === id ? change(g) : g)) })

  return (
    <div role="group" aria-label={`Editing ${item.name || 'new item'}`} className="space-y-4 rounded-lg border border-brand-100 bg-brand-50/40 p-4">
      {errors && errors.length > 0 && (
        <ul className="list-disc space-y-0.5 pl-5 text-sm text-safety-fg">
          {errors.map((e, i) => (
            <li key={i}>{e}</li>
          ))}
        </ul>
      )}
      <div className="grid gap-3 sm:grid-cols-[1fr_8rem]">
        <div>
          <label htmlFor={ids.name} className="block text-sm font-medium text-slate-800">
            Item name
          </label>
          <input id={ids.name} value={item.name} maxLength={80} onChange={(e) => onChange({ ...item, name: e.target.value })} className={input} />
        </div>
        <div>
          <label htmlFor={ids.price} className="block text-sm font-medium text-slate-800">
            Price ($)
          </label>
          <input
            id={ids.price}
            inputMode="decimal"
            value={price}
            aria-invalid={priceValid ? undefined : true}
            onChange={(e) => {
              setPrice(e.target.value)
              const cents = parsePrice(e.target.value)
              if (cents !== null) {
                onChange({ ...item, priceCents: cents })
              }
            }}
            className={input}
          />
          {!priceValid && <p className="mt-1 text-xs text-safety-fg">Enter an amount such as 12.50.</p>}
        </div>
      </div>
      <div>
        <label htmlFor={ids.description} className="block text-sm font-medium text-slate-800">
          Description (optional)
        </label>
        <textarea
          id={ids.description}
          rows={2}
          maxLength={300}
          value={item.description ?? ''}
          onChange={(e) => onChange({ ...item, description: e.target.value || null })}
          className={input}
        />
      </div>
      <fieldset>
        <legend className="text-sm font-medium text-slate-800">Tags (as you state them; the assistant never calls a dish safe for an allergy)</legend>
        <div className="mt-2 flex flex-wrap gap-3">
          {menuTags.map(([tag, label]) => (
            <label key={tag} className="flex items-center gap-1.5 text-sm text-slate-700">
              <input
                type="checkbox"
                checked={item.tags.includes(tag)}
                onChange={(e) => onChange({ ...item, tags: e.target.checked ? [...item.tags, tag] : item.tags.filter((t) => t !== tag) })}
                className="h-4 w-4 rounded border-slate-300"
              />
              {label}
            </label>
          ))}
        </div>
      </fieldset>
      <label className="flex items-center gap-2 text-sm text-slate-700">
        <input type="checkbox" checked={item.available} onChange={(e) => onChange({ ...item, available: e.target.checked })} className="h-4 w-4 rounded border-slate-300" />
        Offered (untick to hide it from callers until further notice)
      </label>
      {categoryChoices.length > 0 && (
        <label className="flex items-center gap-2 text-sm text-slate-700">
          <input
            type="checkbox"
            checked={!item.skipCategoryChoices}
            onChange={(e) => onChange({ ...item, skipCategoryChoices: !e.target.checked })}
            className="h-4 w-4 rounded border-slate-300"
          />
          Ask the category's choices ({categoryChoices.join(', ')})
        </label>
      )}

      <div className="space-y-3">
        <p className="text-sm font-medium text-slate-800">Choices</p>
        {item.choiceGroups.map((group) => (
          <GroupEditor
            key={group.id}
            item={item.name || 'this item'}
            group={group}
            onChange={(change) => setGroup(group.id, change)}
            onRemove={() => onChange({ ...item, choiceGroups: item.choiceGroups.filter((g) => g.id !== group.id) })}
          />
        ))}
        <Button onClick={() => onChange({ ...item, choiceGroups: [...item.choiceGroups, emptyGroup()] })}>Add a choice (size, extras…)</Button>
      </div>
      <div className="flex justify-end">
        <Button variant="primary" onClick={onDone}>
          Done
        </Button>
      </div>
    </div>
  )
}

function GroupEditor({ item, group, onChange, onRemove }: { item: string; group: ChoiceGroup; onChange: (change: (g: ChoiceGroup) => ChoiceGroup) => void; onRemove: () => void }) {
  const ids = { name: useId(), min: useId(), max: useId() }
  const label = group.name || 'new choice'
  return (
    <div role="group" aria-label={`Choice ${label} on ${item}`} className="space-y-2 rounded-lg border border-slate-200 bg-white p-3">
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-0 flex-1 basis-40">
          <label htmlFor={ids.name} className="block text-xs font-medium text-slate-700">
            Choice name
          </label>
          <input id={ids.name} value={group.name} placeholder="Size" onChange={(e) => onChange((g) => ({ ...g, name: e.target.value }))} className="mt-1 block w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
        </div>
        <div>
          <label htmlFor={ids.min} className="block text-xs font-medium text-slate-700">
            At least
          </label>
          <input id={ids.min} type="number" min={0} value={group.min} onChange={(e) => onChange((g) => ({ ...g, min: Number(e.target.value) }))} className="mt-1 block w-20 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
        </div>
        <div>
          <label htmlFor={ids.max} className="block text-xs font-medium text-slate-700">
            At most
          </label>
          <input id={ids.max} type="number" min={1} value={group.max} onChange={(e) => onChange((g) => ({ ...g, max: Number(e.target.value) }))} className="mt-1 block w-20 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
        </div>
        <Button variant="ghost" onClick={onRemove} aria-label={`Remove the choice ${label}`}>
          Remove
        </Button>
      </div>
      <p className="text-xs text-slate-500">{group.min > 0 ? 'Required: ' : ''}{groupRule(group)}.</p>
      <ul className="space-y-1.5">
        {group.options.map((option, i) => (
          <OptionRow
            key={option.id}
            label={`${label} option ${i + 1}`}
            name={option.name}
            delta={option.priceDeltaCents}
            onChange={(name, delta) => onChange((g) => ({ ...g, options: g.options.map((o) => (o.id === option.id ? { ...o, name, priceDeltaCents: delta } : o)) }))}
            onRemove={() => onChange((g) => ({ ...g, options: g.options.filter((o) => o.id !== option.id) }))}
          />
        ))}
      </ul>
      <Button variant="ghost" onClick={() => onChange((g) => ({ ...g, options: [...g.options, { id: newId('op'), name: '', priceDeltaCents: 0 }] }))}>
        Add option
      </Button>
    </div>
  )
}

function OptionRow({ label, name, delta, onChange, onRemove }: { label: string; name: string; delta: number; onChange: (name: string, delta: number) => void; onRemove: () => void }) {
  const [price, setPrice] = useState(delta === 0 ? '' : priceText(delta))
  const valid = price.trim() === '' || parsePrice(price) !== null
  return (
    <li className="flex flex-wrap items-center gap-2">
      <input aria-label={`${label} name`} value={name} placeholder="Large" onChange={(e) => onChange(e.target.value, delta)} className="min-w-0 flex-1 basis-32 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
      <input
        aria-label={`${label} price change ($)`}
        aria-invalid={valid ? undefined : true}
        inputMode="decimal"
        value={price}
        placeholder="+0.00"
        onChange={(e) => {
          setPrice(e.target.value)
          const cents = e.target.value.trim() === '' ? 0 : parsePrice(e.target.value)
          if (cents !== null) {
            onChange(name, cents)
          }
        }}
        className="w-24 rounded-lg border border-slate-300 px-2 py-1.5 text-sm"
      />
      <IconButton label={`Remove ${label}`} icon="close" onClick={onRemove} />
    </li>
  )
}

// --- publish, versions, import ---

function PublishPanel({
  api,
  draft,
  onClose,
  onConflict,
  onInvalid,
  onPublished,
}: {
  api: MenuApi
  draft: MenuDraft
  onClose: () => void
  onConflict: (message: string) => void
  onInvalid: (placed: { byItem: Map<string, string[]>; other: string[] }) => void
  onPublished: (live: LiveMenu) => void
}) {
  const [busy, setBusy] = useState(false)
  const names = new Map(itemsOf(draft.menu).map((i) => [i.id, i.name]))
  const lines = [
    ...draft.changes.added.map((id) => `Added: ${names.get(id) ?? id}`),
    ...draft.changes.changed.map((id) => `Changed: ${names.get(id) ?? id}`),
    ...draft.changes.removed.map((id) => `Removed: an item (${id})`),
  ]

  async function publish() {
    setBusy(true)
    try {
      onPublished(await api.publish(draft.version))
    } catch (failure: unknown) {
      if (failure instanceof ApiError && failure.status === 409) {
        onConflict(failure.message)
      } else if (failure instanceof ApiError && failure.status === 400) {
        onInvalid(placeMenuErrors((failure.problem as { errors?: Record<string, string[]> } | null)?.errors ?? {}, draft.menu))
      } else if (!(failure instanceof UnauthorizedError)) {
        onConflict('The menu could not be published. Try again.')
      }
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card title="Publish the menu">
      <div className="space-y-3 text-sm text-slate-700">
        <p>Callers will order from this menu from the next call. These changes go live:</p>
        <ul className="max-h-60 list-disc overflow-y-auto pl-5">
          {lines.map((line, i) => (
            <li key={i}>{line}</li>
          ))}
        </ul>
        <div className="flex gap-2">
          <Button variant="primary" disabled={busy} onClick={() => void publish()}>
            {busy ? 'Publishing…' : 'Publish now'}
          </Button>
          <Button onClick={onClose}>Cancel</Button>
        </div>
      </div>
    </Card>
  )
}

function VersionsPanel({ api, draftVersion, timeZone, onClose, onRestored }: { api: MenuApi; draftVersion: number; timeZone: string | null; onClose: () => void; onRestored: (draft: MenuDraft, version: number) => void }) {
  const [versions, setVersions] = useState<MenuVersion[] | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    api.versions({ signal: controller.signal }).then(setVersions, () => undefined)
    return () => controller.abort()
  }, [api])

  return (
    <Card title="Published versions" actions={<Button variant="ghost" onClick={onClose}>Close</Button>} padded={false}>
      {!versions ? (
        <div className="p-5">
          <Skeleton label="Loading versions…" lines={3} />
        </div>
      ) : versions.length === 0 ? (
        <p className="px-5 py-6 text-sm text-slate-600">Nothing published yet.</p>
      ) : (
        <ul className="divide-y divide-slate-100">
          {versions.map((v, i) => (
            <li key={v.version} className="flex flex-wrap items-center justify-between gap-3 px-5 py-3 text-sm">
              <span>
                Version {v.version} {i === 0 && <StatusPill tone="success" label="Live" />}{' '}
                <span className="text-slate-500">{savedText('published', v.publishedAtUtc, v.publishedBy, timeZone)}</span>
              </span>
              {i > 0 && (
                <Button
                  onClick={() => {
                    setError(null)
                    api.restore(v.version, draftVersion).then(
                      (draft) => onRestored(draft, v.version),
                      (failure: unknown) => setError(failure instanceof ApiError ? failure.message : 'The version could not be restored.'),
                    )
                  }}
                >
                  Restore to the draft
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {error && (
        <p role="alert" className="px-5 pb-4 text-sm text-safety-fg">
          {error}
        </p>
      )}
    </Card>
  )
}

const notReadable: Record<'excel' | 'photo' | 'other', string> = {
  excel: 'Excel files cannot be read directly. In Excel choose File, then Save as, then CSV, and choose that file here.',
  photo:
    'Photos and PDFs of a menu cannot be read here yet. Send them to the person who set up your account, and they will turn them into your menu; or type the menu into a spreadsheet and save it as CSV.',
  other: 'This file is not a CSV spreadsheet. Save the menu as CSV and choose that file.',
}

function ImportPanel({ api, draftVersion, onClose, onImported }: { api: MenuApi; draftVersion: number; onClose: () => void; onImported: (draft: MenuDraft) => void }) {
  const ids = { file: useId(), text: useId(), hint: useId() }
  const [csv, setCsv] = useState('')
  const [file, setFile] = useState<{ name: string; size: number } | null>(null)
  const [refused, setRefused] = useState<string | null>(null)
  const [dragging, setDragging] = useState(false)
  const [mode, setMode] = useState<MenuImportMode>('replace')
  const [preview, setPreview] = useState<MenuImportPreview | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function choose(chosen: File | undefined) {
    if (!chosen) return
    setPreview(null)
    setError(null)
    const kind = fileKind(chosen)
    if (kind !== 'csv') {
      setRefused(notReadable[kind])
      setFile(null)
      setCsv('')
      return
    }
    setRefused(null)
    setFile({ name: chosen.name, size: chosen.size })
    setCsv(await chosen.text())
  }

  function remove() {
    setFile(null)
    setCsv('')
    setPreview(null)
    setRefused(null)
  }

  async function run(accept: boolean) {
    setBusy(true)
    setError(null)
    try {
      const result = await api.import(csv, mode, accept, draftVersion)
      if ('errors' in result) {
        setPreview(result)
      } else {
        onImported(result)
      }
    } catch (failure: unknown) {
      if (!(failure instanceof UnauthorizedError)) {
        setError(failure instanceof ApiError ? failure.message : 'The file could not be checked. Try again.')
      }
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card title="Upload a menu file" actions={<Button variant="ghost" onClick={onClose}>Close</Button>}>
      <div className="space-y-4 text-sm">
        {file ? (
          <div className="flex items-center gap-3 rounded-xl border border-slate-200 bg-slate-50 px-4 py-3">
            <Icon name="check" className="h-5 w-5 shrink-0 text-success-fg" />
            <div className="min-w-0 flex-1">
              <p className="truncate font-medium text-slate-900">{file.name}</p>
              <p className="text-xs text-slate-500">{file.size < 1024 ? `${file.size} bytes` : `${Math.round(file.size / 1024)} KB`}, ready to check</p>
            </div>
            <Button onClick={remove} aria-label={`Remove ${file.name}`}>
              Remove
            </Button>
          </div>
        ) : (
          <label
            htmlFor={ids.file}
            onDragOver={(e) => {
              e.preventDefault()
              setDragging(true)
            }}
            onDragLeave={() => setDragging(false)}
            onDrop={(e) => {
              e.preventDefault()
              setDragging(false)
              void choose(e.dataTransfer.files[0])
            }}
            className={`flex cursor-pointer flex-col items-center gap-2 rounded-xl border-2 border-dashed px-4 py-8 text-center transition has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-brand-600 ${
              dragging ? 'border-brand-600 bg-brand-50' : 'border-slate-300 bg-white hover:border-brand-600 hover:bg-slate-50'
            }`}
          >
            <Icon name="upload" className="h-8 w-8 text-brand-600" />
            <span className="text-base font-semibold text-slate-900">Choose your menu file</span>
            <span className="text-slate-600">or drag and drop it here</span>
            <span id={ids.hint} className="text-xs text-slate-500">
              A spreadsheet saved as CSV (Excel: Save as, CSV; Google Sheets: File, Download, CSV)
            </span>
            <input
              id={ids.file}
              type="file"
              accept=".csv,text/csv"
              aria-describedby={ids.hint}
              className="sr-only"
              onChange={(e) => {
                void choose(e.target.files?.[0])
                e.target.value = '' // choosing the same file again still reads it
              }}
            />
          </label>
        )}
        {refused && (
          <p role="alert" className="rounded-lg border border-urgent-border bg-urgent-bg px-3 py-2 text-urgent-fg">
            {refused}
          </p>
        )}
        <p className="text-slate-600">
          One row per item, with the columns Category, Item, Description, Price, Tags and Choices.{' '}
          <a href="/menu-example.csv" download className="font-medium text-brand-700 underline">
            Download an example
          </a>
          . Nothing changes until you accept, and the result goes to the draft: callers hear it only after you publish.
        </p>
        <details className="rounded-lg border border-slate-200 px-3 py-2" open={csv !== '' && !file}>
          <summary className="cursor-pointer font-medium text-slate-800">Paste a spreadsheet instead</summary>
          <label htmlFor={ids.text} className="mt-2 block text-slate-700">
            Paste the rows here, with the header row first
          </label>
          <textarea
            id={ids.text}
            rows={5}
            value={csv}
            onChange={(e) => {
              setCsv(e.target.value)
              setFile(null)
              setPreview(null)
              setRefused(null)
            }}
            placeholder={'Category,Item,Price,Choices\nBiryanis,Chicken biryani,14.00,"Portion*: Single, Family +12.00"'}
            className="mt-1 block w-full rounded-lg border border-slate-300 p-2 font-mono text-xs"
          />
        </details>
        <fieldset>
          <legend className="font-medium text-slate-800">What to do with it</legend>
          <div className="mt-1 flex flex-wrap gap-4">
            {(
              [
                ['replace', 'Replace the whole draft'],
                ['add', 'Add to the draft'],
              ] as const
            ).map(([value, text]) => (
              <label key={value} className="flex items-center gap-2 text-slate-700">
                <input type="radio" name="importMode" checked={mode === value} onChange={() => setMode(value)} />
                {text}
              </label>
            ))}
          </div>
        </fieldset>
        <div className="flex flex-wrap gap-2">
          <Button variant={preview && preview.errors.length === 0 ? 'secondary' : 'primary'} disabled={busy || csv.trim() === ''} onClick={() => void run(false)}>
            {busy && !preview ? 'Checking…' : 'Check the file'}
          </Button>
          {preview && preview.errors.length === 0 && (
            <Button variant="primary" disabled={busy} onClick={() => void run(true)}>
              Accept into the draft
            </Button>
          )}
        </div>
        {error && (
          <p role="alert" className="text-safety-fg">
            {error}
          </p>
        )}
        {preview && (
          <div role="status" className="space-y-2">
            {preview.errors.length === 0 ? (
              <p className="rounded-lg border border-success-border bg-success-bg px-3 py-2 text-success-fg">
                Ready: {preview.items} items in {preview.categories} categories. Accept to put them in the draft.
              </p>
            ) : (
              <div className="rounded-lg border border-safety-border bg-safety-bg px-3 py-2 text-safety-fg">
                <p className="font-medium">
                  {preview.errors.length} {preview.errors.length === 1 ? 'problem' : 'problems'} to fix in the file first:
                </p>
                <ul className="mt-1 list-disc pl-5">
                  {preview.errors.map((e, i) => (
                    <li key={i}>{e.row ? `Line ${e.row}: ${e.message}` : e.message}</li>
                  ))}
                </ul>
              </div>
            )}
          </div>
        )}
      </div>
    </Card>
  )
}
