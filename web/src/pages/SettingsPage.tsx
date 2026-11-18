import { useCallback, useEffect, useId, useState } from 'react'
import { useBlocker } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { BusinessSettings, SettingsView } from '../api/types.ts'
import { useBusiness, useRefreshBusiness } from '../business/context.ts'
import { Button, ButtonLink } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { formatLocalDateTime, tradeLabel } from '../format.ts'
import { HoursEditor } from '../settings/HoursEditor.tsx'
import { FieldErrors, TextField } from '../settings/fields.tsx'
import { fieldId, inputClasses } from '../settings/ids.ts'
import {
  intervalAt,
  postalCodeList,
  sameForm,
  spokenGreeting,
  timeZoneOptions,
  toForm,
  toSettings,
  type OrderingForm,
  type SettingsForm,
} from '../settings/form.ts'

type LoadState = { status: 'loading' } | { status: 'error'; message: string; retry: boolean } | { status: 'ready'; view: SettingsView }

/** The server's 400 errors, placed: plain fields by name, hours by "day:interval". */
interface PageErrors {
  fields: Record<string, string[]>
  hours: Map<string, string[]>
  transferHours: Map<string, string[]>
  /** In page order, for the summary: the message and the id of the input it is about. */
  summary: { message: string; target: string }[]
}

/** Field names in the order the page shows them, so the summary and the focus follow the page. */
const fieldOrder = [
  'businessName',
  'greeting',
  'timeZone',
  'hours',
  'ordering.taxRateBasisPoints',
  'ordering.prepMinutes',
  'ordering.lastOrderMinutesBeforeClose',
  'ordering.maxItems',
  'ordering.maxTotalCents',
  'serviceAreaDescription',
  'servicedPostalCodes',
  'enabledTrades',
  'approvedGuidance',
  'additionalInstructions',
  'notificationEmails',
  'transferNumber',
  'transferHours',
]

function placeErrors(problem: unknown, submitted: SettingsForm): PageErrors {
  const raw = ((problem as { errors?: Record<string, string[]> } | null)?.errors ?? {}) as Record<string, string[]>
  const errors: PageErrors = { fields: {}, hours: new Map(), transferHours: new Map(), summary: [] }
  const ranked: { rank: number; message: string; target: string }[] = []
  for (const [key, messages] of Object.entries(raw)) {
    const interval = /^(hours|transferHours)\[(\d+)\]$/.exec(key)
    const field = interval ? interval[1]! : key
    let target = fieldId(field)
    if (interval) {
      const at = intervalAt(field === 'hours' ? submitted.hours : submitted.transferHours, Number(interval[2]))
      if (at) {
        const map = field === 'hours' ? errors.hours : errors.transferHours
        map.set(`${at.day}:${at.interval}`, [...(map.get(`${at.day}:${at.interval}`) ?? []), ...messages])
        target = `${fieldId(`${field}-${at.day}-${at.interval}`)}-opens`
      } else {
        errors.fields[field] = [...(errors.fields[field] ?? []), ...messages]
      }
    } else {
      errors.fields[field] = [...(errors.fields[field] ?? []), ...messages]
    }
    const rank = fieldOrder.indexOf(field)
    for (const message of messages) {
      ranked.push({ rank: rank < 0 ? fieldOrder.length : rank, message, target })
    }
  }
  errors.summary = ranked.sort((a, b) => a.rank - b.rank).map(({ message, target }) => ({ message, target }))
  return errors
}

/** Business settings (business-settings spec, design S4): every section on one page, saved at once. Staff see them read-only. */
export function SettingsPage() {
  const api = useApi()
  const { role, businessType } = useBusiness()
  const refreshBusiness = useRefreshBusiness()
  const load = useCallback((opts: { signal: AbortSignal }) => api.getSettings(opts), [api])
  const save = useCallback((version: number, settings: BusinessSettings) => api.saveSettings(version, settings), [api])

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Settings</h1>
        <p className="mt-1 text-sm text-slate-600">How your assistant answers, when you are open, and where alerts and transfers go.</p>
      </header>
      {businessType === 'restaurant' && (
        <Card title="Menu">
          <div className="flex flex-wrap items-center justify-between gap-3 text-sm text-slate-600">
            <p>The menu callers order from: items, prices, sizes and extras. Upload a spreadsheet or edit it, then publish.</p>
            <ButtonLink to="/menu" variant="primary">
              Open the menu
            </ButtonLink>
          </div>
        </Card>
      )}
      <SettingsPanel load={load} save={save} readOnly={role === 'staff'} onSaved={refreshBusiness} />
    </section>
  )
}

/**
 * Loads and edits one business's settings: the member's own (Settings page) or any business's (admin area,
 * tenant-onboarding design O6). `load` and `save` must be stable (useCallback).
 */
export function SettingsPanel({
  load,
  save,
  readOnly = false,
  onSaved,
}: {
  load: (opts: { signal: AbortSignal }) => Promise<SettingsView>
  save: (version: number, settings: BusinessSettings) => Promise<SettingsView>
  readOnly?: boolean
  onSaved?: () => void
}) {
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<LoadState>({ status: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    load({ signal: controller.signal }).then(
      (view) => setState({ status: 'ready', view }),
      (failure: unknown) => {
        if (failure instanceof UnauthorizedError || controller.signal.aborted) {
          return
        }
        const missing = failure instanceof ApiError && failure.status === 404
        setState({ status: 'error', message: missing ? failure.message : 'The settings could not be loaded.', retry: !missing })
      },
    )
    return () => controller.abort()
  }, [load, attempt])

  return (
    <>
      {state.status === 'loading' && <Skeleton label="Loading settings…" lines={8} />}

      {state.status === 'error' && (
        <div role="alert" className="space-y-3 rounded-xl border border-safety-border bg-safety-bg p-5">
          <p className="text-safety-fg">{state.message}</p>
          {state.retry && (
            <Button
              onClick={() => {
                setState({ status: 'loading' })
                setAttempt((n) => n + 1)
              }}
            >
              Try again
            </Button>
          )}
        </div>
      )}

      {state.status === 'ready' && <SettingsEditor initial={state.view} save={save} readOnly={readOnly} onSaved={onSaved} />}
    </>
  )
}

function SettingsEditor({
  initial,
  save: saveSettings,
  readOnly,
  onSaved,
}: {
  initial: SettingsView
  save: (version: number, settings: BusinessSettings) => Promise<SettingsView>
  readOnly: boolean
  onSaved?: () => void
}) {
  const [view, setView] = useState(initial)
  const [saved, setSaved] = useState(() => toForm(initial.settings))
  const [draft, setDraft] = useState(saved)
  const [saving, setSaving] = useState(false)
  const [errors, setErrors] = useState<PageErrors | null>(null)
  const [conflict, setConflict] = useState<SettingsView | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [justSaved, setJustSaved] = useState(false)
  const [focusTarget, setFocusTarget] = useState<{ id: string } | null>(null)
  const dirty = !sameForm(draft, saved)

  // Leaving with unsaved changes: an in-page question for links, the browser's own for closing the tab.
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && !saving && currentLocation.pathname !== nextLocation.pathname)
  useEffect(() => {
    if (!dirty) {
      return
    }
    const onBeforeUnload = (event: BeforeUnloadEvent) => event.preventDefault()
    window.addEventListener('beforeunload', onBeforeUnload)
    return () => window.removeEventListener('beforeunload', onBeforeUnload)
  }, [dirty])

  useEffect(() => {
    if (focusTarget) {
      document.getElementById(focusTarget.id)?.focus()
    }
  }, [focusTarget])

  function edit(change: Partial<SettingsForm>) {
    setDraft((current) => ({ ...current, ...change }))
    setJustSaved(false)
  }

  function adopt(next: SettingsView) {
    const form = toForm(next.settings)
    setView(next)
    setSaved(form)
    setDraft(form)
    setErrors(null)
    setConflict(null)
    setFailure(null)
  }

  async function save() {
    setSaving(true)
    setFailure(null)
    setJustSaved(false)
    const submitted = draft
    try {
      adopt(await saveSettings(view.version, toSettings(submitted)))
      setJustSaved(true)
      onSaved?.()
    } catch (error: unknown) {
      if (error instanceof UnauthorizedError) {
        return
      }
      if (error instanceof ApiError && error.status === 400) {
        const placed = placeErrors(error.problem, submitted)
        setErrors(placed)
        setFocusTarget({ id: placed.summary[0]?.target ?? 'settings-error-summary' })
      } else if (error instanceof ApiError && error.status === 409) {
        setConflict((error.problem as { current?: SettingsView } | null)?.current ?? null)
        setErrors(null)
      } else {
        setFailure('The settings could not be saved. Check your connection and try again.')
      }
    } finally {
      setSaving(false)
    }
  }

  const limits = view.limits
  const fieldErrors = errors?.fields ?? {}
  const zones = timeZoneOptions(draft.timeZone)
  const postalCount = postalCodeList(draft.postalCodes).length

  return (
    <div className="space-y-6 pb-24">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-slate-600">
        <span className="inline-flex items-center gap-1.5">
          <Icon name="clock" className="h-4 w-4 text-slate-400" />
          {lastSaved(view, draft.timeZone)}
        </span>
        <span>Changes apply from the next call.</span>
      </div>

      {justSaved && (
        <p role="status" className="flex items-center gap-2 rounded-xl border border-success-border bg-success-bg px-4 py-3 text-sm text-success-fg">
          <Icon name="check" className="h-4 w-4" />
          Settings saved. Changes apply from the next call.
        </p>
      )}

      {conflict && (
        <div role="alert" className="space-y-3 rounded-xl border border-urgent-border bg-urgent-bg p-5 text-sm text-urgent-fg">
          <p className="font-medium">
            Someone else saved these settings{conflict.updatedAtUtc ? ` on ${formatLocalDateTime(conflict.updatedAtUtc, conflict.settings.timeZone)}` : ''}. Your
            changes were not saved.
          </p>
          <p>Load their version to see what changed, or keep your changes: saving again will replace their version.</p>
          <div className="flex flex-wrap gap-2">
            <Button variant="primary" onClick={() => adopt(conflict)}>
              Load their version
            </Button>
            <Button
              onClick={() => {
                setView(conflict)
                setSaved(toForm(conflict.settings))
                setConflict(null)
              }}
            >
              Keep my changes
            </Button>
          </div>
        </div>
      )}

      {failure && (
        <p role="alert" className="rounded-xl border border-safety-border bg-safety-bg px-4 py-3 text-sm text-safety-fg">
          {failure}
        </p>
      )}

      {errors && errors.summary.length > 0 && (
        <div id="settings-error-summary" tabIndex={-1} role="alert" className="rounded-xl border border-safety-border bg-safety-bg p-5 text-sm text-safety-fg">
          <h2 className="font-semibold">Some settings need attention. Nothing was saved.</h2>
          <ul className="mt-2 list-disc space-y-1 pl-5">
            {errors.summary.map(({ message, target }) => (
              <li key={`${target}:${message}`}>
                <a
                  href={`#${target}`}
                  className="underline"
                  onClick={(event) => {
                    event.preventDefault()
                    setFocusTarget({ id: target })
                  }}
                >
                  {message}
                </a>
              </li>
            ))}
          </ul>
        </div>
      )}

      {readOnly && (
        <p className="flex items-center gap-2 rounded-xl border border-info-border bg-info-bg px-4 py-3 text-sm text-info-fg">
          <Icon name="user" className="h-4 w-4" />
          Only an owner of the business can change these settings.
        </p>
      )}

      {/* Disabling the fieldset disables every control in it: staff see the settings, read-only. */}
      <fieldset disabled={readOnly} className="m-0 min-w-0 space-y-6 border-0 p-0">
        <Card title="Business">
          <div className="space-y-5">
            <TextField
              name="businessName"
              label="Business name"
              value={draft.businessName}
              onChange={(businessName) => edit({ businessName })}
              maxLength={limits.businessName}
              errors={fieldErrors.businessName}
            />
            <div className="space-y-3">
              <TextField
                name="greeting"
                label="Greeting"
                hint="What the assistant says when it answers a call."
                value={draft.greeting}
                onChange={(greeting) => edit({ greeting })}
                maxLength={limits.greeting}
                multiline
                rows={2}
                errors={fieldErrors.greeting}
              />
              <div role="note" aria-label="Callers hear" className="rounded-lg border border-brand-100 bg-brand-50 px-4 py-3">
                <p className="text-xs font-semibold tracking-wide text-brand-700 uppercase">Callers hear</p>
                <p className="mt-1 text-sm text-slate-800">“{spokenGreeting(draft.businessName, draft.greeting, limits, draft.announceAi)}”</p>
                {draft.announceAi && <p className="mt-1 text-xs text-slate-500">If your greeting does not say it is an AI assistant, this is added in front.</p>}
              </div>
              <div>
                <label className="flex items-center gap-2 text-sm font-medium text-slate-800">
                  <input
                    id={fieldId('announceAi')}
                    type="checkbox"
                    checked={draft.announceAi}
                    onChange={(e) => edit({ announceAi: e.target.checked })}
                    aria-describedby={`${fieldId('announceAi')}-hint`}
                    className="h-4 w-4 rounded border-slate-300 text-brand-600 focus:ring-brand-600"
                  />
                  Say it is an AI assistant at the start of calls
                </label>
                <p id={`${fieldId('announceAi')}-hint`} className="mt-1 text-sm text-slate-500">
                  When this is off, callers hear only your greeting. The assistant still says it is an AI assistant if a caller asks, and never says it is a
                  person.
                </p>
              </div>
            </div>
            <div>
              <label htmlFor={fieldId('timeZone')} className="block text-sm font-medium text-slate-800">
                Time zone
              </label>
              <select
                id={fieldId('timeZone')}
                value={draft.timeZone}
                onChange={(e) => edit({ timeZone: e.target.value })}
                aria-invalid={fieldErrors.timeZone ? true : undefined}
                className={`${inputClasses(Boolean(fieldErrors.timeZone))} mt-1.5 sm:max-w-sm`}
              >
                <optgroup label="United States">
                  {zones.us.map((zone) => (
                    <option key={zone} value={zone}>
                      {zone.replaceAll('_', ' ')}
                    </option>
                  ))}
                </optgroup>
                <optgroup label="All time zones">
                  {zones.others.map((zone) => (
                    <option key={zone} value={zone}>
                      {zone.replaceAll('_', ' ')}
                    </option>
                  ))}
                </optgroup>
              </select>
              <FieldErrors id={`${fieldId('timeZone')}-errors`} messages={fieldErrors.timeZone} />
            </div>
          </div>
        </Card>

        <Card title="Opening hours">
          <p className="mb-3 text-sm text-slate-600">In your time zone. Bookings are offered, and calls are counted as after hours, from these.</p>
          <HoursEditor name="hours" days={draft.hours} onChange={(hours) => edit({ hours })} errors={errors?.hours ?? new Map()} />
          <FieldErrors id={`${fieldId('hours')}-errors`} messages={fieldErrors.hours} />
        </Card>

        {draft.ordering && (
          <PhoneOrdersCard
            ordering={draft.ordering}
            errors={fieldErrors}
            onChange={(change) => edit({ ordering: { ...draft.ordering!, ...change } })}
          />
        )}

        <Card title="Service area">
          <div className="space-y-5">
            <TextField
              name="serviceAreaDescription"
              label="Description"
              hint="How the assistant describes where you work, for example “Springfield and towns within 20 miles”."
              value={draft.serviceAreaDescription}
              onChange={(serviceAreaDescription) => edit({ serviceAreaDescription })}
              maxLength={limits.serviceAreaDescription}
              multiline
              rows={2}
              errors={fieldErrors.serviceAreaDescription}
            />
            <div>
              <TextField
                name="servicedPostalCodes"
                label="Postal codes served"
                hint="One per line, or separated by commas."
                value={draft.postalCodes}
                onChange={(postalCodes) => edit({ postalCodes })}
                multiline
                rows={3}
                errors={fieldErrors.servicedPostalCodes}
              />
              <p className="mt-1 text-right text-xs text-slate-500 tabular-nums">
                {postalCount} of {limits.servicedPostalCodes} postal codes
              </p>
            </div>
          </div>
        </Card>

        {/* Trades are for home services only (business-types). */}
        {view.settings.businessType !== 'restaurant' && (
          <Card title="Services">
            <fieldset>
              <legend className="text-sm text-slate-600">The trades your assistant takes calls for.</legend>
              <div className="mt-3 flex flex-wrap gap-3">
                {view.availableTrades.map((trade, i) => (
                  <label key={trade} className="flex items-center gap-2 rounded-lg border border-slate-200 px-3 py-2 text-sm font-medium text-slate-800 has-checked:border-brand-600 has-checked:bg-brand-50">
                    <input
                      id={i === 0 ? fieldId('enabledTrades') : undefined}
                      type="checkbox"
                      checked={draft.enabledTrades.includes(trade)}
                      onChange={(e) =>
                        edit({ enabledTrades: e.target.checked ? [...draft.enabledTrades, trade] : draft.enabledTrades.filter((t) => t !== trade) })
                      }
                      className="h-4 w-4 rounded border-slate-300 text-brand-600 focus:ring-brand-600"
                    />
                    {tradeLabel(trade)}
                  </label>
                ))}
              </div>
            </fieldset>
            <FieldErrors id={`${fieldId('enabledTrades')}-errors`} messages={fieldErrors.enabledTrades} />
          </Card>
        )}

        <Card title="What the assistant may say">
          <div className="space-y-5">
            <p className="text-sm text-slate-600">Safety instructions (gas, sparks, carbon monoxide) come from the platform and cannot be changed here.</p>
            <TextField
              name="approvedGuidance"
              label="Approved tips"
              hint="Simple tips the assistant may share, for example where the main water shut-off usually is."
              value={draft.approvedGuidance}
              onChange={(approvedGuidance) => edit({ approvedGuidance })}
              maxLength={limits.approvedGuidance}
              multiline
              rows={4}
              errors={fieldErrors.approvedGuidance}
            />
            <TextField
              name="additionalInstructions"
              label="Extra instructions"
              hint="How you like calls handled, for example “Ask for the best time to reach the caller.”"
              value={draft.additionalInstructions}
              onChange={(additionalInstructions) => edit({ additionalInstructions })}
              maxLength={limits.additionalInstructions}
              multiline
              rows={4}
              errors={fieldErrors.additionalInstructions}
            />
          </div>
        </Card>

        <AlertsCard
          addresses={draft.notificationEmails}
          max={limits.notificationEmails}
          errors={fieldErrors.notificationEmails}
          onChange={(notificationEmails) => edit({ notificationEmails })}
        />

        <Card title="Transfers">
          <div className="space-y-5">
            <TextField
              name="transferNumber"
              label="Transfer number"
              type="tel"
              placeholder="+12175550199"
              hint="Callers who ask for a person are transferred here. Use the international format. Leave it empty to offer a callback instead."
              value={draft.transferNumber}
              onChange={(transferNumber) => edit({ transferNumber })}
              errors={fieldErrors.transferNumber}
            />
            <fieldset>
              <legend className="text-sm font-medium text-slate-800">When to transfer</legend>
              <div className="mt-2 flex flex-wrap gap-4">
                {(
                  [
                    ['opening', 'During opening hours'],
                    ['custom', 'Custom hours'],
                  ] as const
                ).map(([mode, label]) => (
                  <label key={mode} className="flex items-center gap-2 text-sm text-slate-800">
                    <input
                      type="radio"
                      name="transferHoursMode"
                      checked={draft.transferHoursMode === mode}
                      onChange={() => edit({ transferHoursMode: mode, ...(mode === 'custom' && draft.transferHoursMode !== 'custom' ? { transferHours: draft.hours } : {}) })}
                      className="h-4 w-4 border-slate-300 text-brand-600 focus:ring-brand-600"
                    />
                    {label}
                  </label>
                ))}
              </div>
            </fieldset>
            {draft.transferHoursMode === 'custom' && (
              <HoursEditor name="transferHours" days={draft.transferHours} onChange={(transferHours) => edit({ transferHours })} errors={errors?.transferHours ?? new Map()} />
            )}
            <FieldErrors id={`${fieldId('transferHours')}-errors`} messages={fieldErrors.transferHours} />
          </div>
        </Card>
      </fieldset>

      {dirty && !readOnly && (
        <div className="sticky bottom-4 z-10 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white/95 px-5 py-3 shadow-lg backdrop-blur">
          <p className="text-sm font-medium text-slate-800">You have unsaved changes.</p>
          <div className="flex gap-2">
            <Button
              disabled={saving}
              onClick={() => {
                setDraft(saved)
                setErrors(null)
                setFailure(null)
              }}
            >
              Discard
            </Button>
            <Button variant="primary" disabled={saving} onClick={() => void save()}>
              {saving ? 'Saving…' : 'Save changes'}
            </Button>
          </div>
        </div>
      )}

      {blocker.state === 'blocked' && <LeaveDialog onStay={() => blocker.reset()} onLeave={() => blocker.proceed()} />}
    </div>
  )
}

/** Restaurants (phone-ordering design P7): whether the assistant takes orders, and their rules. Pickup only, paid at pickup. */
function PhoneOrdersCard({
  ordering,
  errors,
  onChange,
}: {
  ordering: OrderingForm
  errors: Record<string, string[]>
  onChange: (change: Partial<OrderingForm>) => void
}) {
  const hintId = useId()
  const aheadHintId = useId()
  return (
    <Card title="Phone orders">
      <div className="space-y-5">
        <div>
          <label className="flex items-center gap-2 text-sm font-medium text-slate-800">
            <input
              id={fieldId('ordering.acceptingOrders')}
              type="checkbox"
              checked={ordering.acceptingOrders}
              onChange={(e) => onChange({ acceptingOrders: e.target.checked })}
              aria-describedby={hintId}
              className="h-4 w-4 rounded border-slate-300 text-brand-600 focus:ring-brand-600"
            />
            Take orders by phone
          </label>
          <p id={hintId} className="mt-1 text-sm text-slate-500">
            Orders are for pickup and paid at pickup. When this is off, the assistant gives your opening hours and offers to transfer callers.
          </p>
        </div>
        <div>
          <label className="flex items-center gap-2 text-sm font-medium text-slate-800">
            <input
              id={fieldId('ordering.acceptOrdersAhead')}
              type="checkbox"
              checked={ordering.acceptOrdersAhead}
              disabled={!ordering.acceptingOrders}
              onChange={(e) => onChange({ acceptOrdersAhead: e.target.checked })}
              aria-describedby={aheadHintId}
              className="h-4 w-4 rounded border-slate-300 text-brand-600 focus:ring-brand-600"
            />
            Accept orders ahead while closed
          </label>
          <p id={aheadHintId} className="mt-1 text-sm text-slate-500">
            Before you open, callers can order for pickup later the same day; the earliest pickup is your opening time plus the preparation time. When this is
            off, the assistant tells callers when phone orders open and takes no order until then.
          </p>
        </div>
        <div className="grid gap-5 sm:grid-cols-2">
          <TextField
            name="ordering.taxRateBasisPoints"
            label="Tax rate"
            hint="Added to every order."
            inputMode="decimal"
            suffix="%"
            value={ordering.taxRatePercent}
            onChange={(taxRatePercent) => onChange({ taxRatePercent })}
            errors={errors['ordering.taxRateBasisPoints']}
          />
          <TextField
            name="ordering.prepMinutes"
            label="Preparation time"
            hint="The earliest pickup is this long after the order."
            inputMode="numeric"
            suffix="minutes"
            value={ordering.prepMinutes}
            onChange={(prepMinutes) => onChange({ prepMinutes })}
            errors={errors['ordering.prepMinutes']}
          />
          <TextField
            name="ordering.lastOrderMinutesBeforeClose"
            label="Last orders"
            hint="How long before closing the last phone order is taken."
            inputMode="numeric"
            suffix="minutes before closing"
            value={ordering.lastOrderMinutesBeforeClose}
            onChange={(lastOrderMinutesBeforeClose) => onChange({ lastOrderMinutesBeforeClose })}
            errors={errors['ordering.lastOrderMinutesBeforeClose']}
          />
          <TextField
            name="ordering.maxItems"
            label="Largest order"
            hint="Larger orders are offered a transfer to a person."
            inputMode="numeric"
            suffix="items"
            value={ordering.maxItems}
            onChange={(maxItems) => onChange({ maxItems })}
            errors={errors['ordering.maxItems']}
          />
          <TextField
            name="ordering.maxTotalCents"
            label="Largest order total"
            hint="Before tax. Larger orders are offered a transfer."
            inputMode="decimal"
            suffix="dollars"
            value={ordering.maxTotalDollars}
            onChange={(maxTotalDollars) => onChange({ maxTotalDollars })}
            errors={errors['ordering.maxTotalCents']}
          />
        </div>
      </div>
    </Card>
  )
}

function lastSaved(view: SettingsView, timeZone: string): string {
  if (!view.updatedAtUtc) {
    return 'Not saved from the dashboard yet.'
  }
  const at = formatLocalDateTime(view.updatedAtUtc, timeZone)
  const by = { self: ' by you', other: ' by another member', platform: ' by Dispatch AI' }
  return `Last saved ${at}${view.updatedBy ? by[view.updatedBy] : ''}.`
}

function AlertsCard({ addresses, max, errors, onChange }: { addresses: string[]; max: number; errors: string[] | undefined; onChange: (addresses: string[]) => void }) {
  return (
    <Card title="Alerts">
      <p className="text-sm text-slate-600">Urgent calls, safety escalations and transfer requests are emailed to these addresses, up to {max}.</p>
      {addresses.length === 0 && (
        <p className="mt-3 rounded-lg border border-urgent-border bg-urgent-bg px-3 py-2 text-sm text-urgent-fg">No addresses: urgent calls are not emailed to anyone.</p>
      )}
      <ul className="mt-3 space-y-2">
        {addresses.map((address, i) => (
          <li key={i} className="flex items-center gap-2">
            <input
              id={i === 0 ? fieldId('notificationEmails') : undefined}
              type="email"
              value={address}
              aria-label={`Alert address ${i + 1}`}
              aria-invalid={errors ? true : undefined}
              onChange={(e) => onChange(addresses.map((a, j) => (j === i ? e.target.value : a)))}
              className={`${inputClasses(Boolean(errors))} sm:max-w-md`}
            />
            <Button variant="ghost" aria-label={`Remove alert address ${i + 1}`} onClick={() => onChange(addresses.filter((_, j) => j !== i))}>
              Remove
            </Button>
          </li>
        ))}
      </ul>
      <FieldErrors id={`${fieldId('notificationEmails')}-errors`} messages={errors} />
      <div className="mt-3">
        <Button id={addresses.length === 0 ? fieldId('notificationEmails') : undefined} disabled={addresses.length >= max} onClick={() => onChange([...addresses, ''])}>
          Add address
        </Button>
      </div>
    </Card>
  )
}

function LeaveDialog({ onStay, onLeave }: { onStay: () => void; onLeave: () => void }) {
  const titleId = useId()
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => event.key === 'Escape' && onStay()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onStay])
  return (
    <div className="fixed inset-0 z-30 flex items-center justify-center bg-slate-900/40 p-4">
      <div role="alertdialog" aria-modal="true" aria-labelledby={titleId} className="w-full max-w-sm space-y-4 rounded-xl bg-white p-6 shadow-xl">
        <h2 id={titleId} className="text-base font-semibold text-slate-900">
          Leave without saving?
        </h2>
        <p className="text-sm text-slate-600">Your changes to the settings will be lost.</p>
        <div className="flex justify-end gap-2">
          <Button variant="primary" autoFocus onClick={onStay}>
            Stay
          </Button>
          <Button onClick={onLeave}>Leave</Button>
        </div>
      </div>
    </div>
  )
}
