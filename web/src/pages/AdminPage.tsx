import { useEffect, useId, useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { AdminBusiness, BusinessType } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { StatusPill } from '../components/StatusPill.tsx'
import { formatLocalDateTime, tradeLabel } from '../format.ts'
import { timeZoneOptions } from '../settings/form.ts'

const trades = ['plumbing', 'hvac', 'electrical']

const types: [BusinessType, string][] = [
  ['home_services', 'Home services (plumbing, HVAC, electrical)'],
  ['restaurant', 'Restaurant (phone orders)'],
]

const typeLabel = (type: BusinessType) => (type === 'restaurant' ? 'Restaurant' : 'Home services')

/** The platform admin area (tenant-onboarding design O6): every business, and creating one. */
export function AdminPage() {
  const api = useApi()
  const [attempt, setAttempt] = useState(0)
  const [businesses, setBusinesses] = useState<AdminBusiness[] | null>(null)
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    const controller = new AbortController()
    api.admin.listBusinesses({ signal: controller.signal }).then(setBusinesses, (failure: unknown) => {
      if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
        setFailed(true)
      }
    })
    return () => controller.abort()
  }, [api, attempt])

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Admin</h1>
        <p className="mt-1 text-sm text-slate-600">Set up businesses and invite their owners. Everything you change here is logged.</p>
      </header>

      <CreateBusiness />

      <Card title="Businesses" padded={false}>
        {failed && (
          <div role="alert" className="space-y-3 p-5">
            <p className="text-safety-fg">The businesses could not be loaded.</p>
            <Button
              onClick={() => {
                setFailed(false)
                setAttempt((n) => n + 1)
              }}
            >
              Try again
            </Button>
          </div>
        )}
        {!failed && !businesses && (
          <div className="p-5">
            <Skeleton label="Loading businesses…" lines={4} />
          </div>
        )}
        {businesses && businesses.length === 0 && <p className="px-5 py-6 text-sm text-slate-600">No businesses yet. Create the first one above.</p>}
        {businesses && businesses.length > 0 && (
          <div className="overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="border-b border-slate-100 text-xs text-slate-500">
                <tr>
                  <th scope="col" className="px-5 py-2.5 font-medium">Business</th>
                  <th scope="col" className="px-5 py-2.5 font-medium">Type</th>
                  <th scope="col" className="px-5 py-2.5 font-medium">Owner</th>
                  <th scope="col" className="px-5 py-2.5 font-medium">Phone number</th>
                  <th scope="col" className="px-5 py-2.5 font-medium">Created</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {businesses.map((b) => (
                  <tr key={b.tenantId}>
                    <td className="px-5 py-3">
                      <Link to={`/admin/businesses/${encodeURIComponent(b.tenantId)}`} className="font-medium text-brand-700 hover:underline">
                        {b.name}
                      </Link>
                      <span className="block text-xs text-slate-500">{b.tenantId}</span>
                    </td>
                    <td className="px-5 py-3 text-slate-700">{typeLabel(b.type)}</td>
                    <td className="px-5 py-3">
                      {b.owners > 0 ? <StatusPill tone="success" label="Joined" /> : <StatusPill tone="urgent" label="Not joined yet" />}
                    </td>
                    <td className="px-5 py-3 text-slate-700">{b.phoneNumber ?? <span className="text-slate-400">None</span>}</td>
                    <td className="px-5 py-3 text-slate-600">{b.createdAtUtc ? formatLocalDateTime(b.createdAtUtc, null) : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </section>
  )
}

function CreateBusiness() {
  const api = useApi()
  const navigate = useNavigate()
  const ids = { id: useId(), name: useId(), timeZone: useId() }
  const [form, setForm] = useState<{ id: string; name: string; timeZone: string; type: BusinessType; trades: string[] }>({
    id: '',
    name: '',
    timeZone: 'America/Chicago',
    type: 'home_services',
    trades: ['plumbing'],
  })
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [failure, setFailure] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const zones = timeZoneOptions(form.timeZone)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setBusy(true)
    setErrors({})
    setFailure(null)
    try {
      // Restaurants have no trades (business-types).
      const created = await api.admin.createBusiness({ ...form, id: form.id.trim(), name: form.name.trim(), trades: form.type === 'restaurant' ? [] : form.trades })
      void navigate(`/admin/businesses/${encodeURIComponent(created.tenantId)}`)
    } catch (error: unknown) {
      if (error instanceof UnauthorizedError) {
        return
      }
      if (error instanceof ApiError && error.status === 400) {
        setErrors((error.problem as { errors?: Record<string, string[]> } | null)?.errors ?? {})
      } else {
        setFailure(error instanceof ApiError && error.status === 409 ? error.message : 'The business could not be created.')
      }
    } finally {
      setBusy(false)
    }
  }

  const fieldError = (name: string, id: string) =>
    errors[name] && (
      <p id={`${id}-error`} className="mt-1 text-sm text-safety-fg">
        {errors[name].join(' ')}
      </p>
    )
  const input = 'mt-1.5 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm focus:border-brand-600'

  return (
    <Card title="Create a business">
      <form onSubmit={(e) => void submit(e)} className="grid gap-4 sm:grid-cols-2">
        <div>
          <label htmlFor={ids.name} className="block text-sm font-medium text-slate-800">
            Business name
          </label>
          <input id={ids.name} required value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} aria-invalid={errors.name ? true : undefined} aria-describedby={errors.name ? `${ids.name}-error` : undefined} className={input} />
          {fieldError('name', ids.name)}
        </div>
        <div>
          <label htmlFor={ids.id} className="block text-sm font-medium text-slate-800">
            Business id
          </label>
          <input id={ids.id} required value={form.id} placeholder="rapid-plumbing" onChange={(e) => setForm({ ...form, id: e.target.value })} aria-invalid={errors.id ? true : undefined} aria-describedby={errors.id ? `${ids.id}-error` : `${ids.id}-hint`} className={input} />
          {fieldError('id', ids.id) || (
            <p id={`${ids.id}-hint`} className="mt-1 text-xs text-slate-500">
              Lowercase letters, digits and hyphens. It cannot be changed later.
            </p>
          )}
        </div>
        <div>
          <label htmlFor={ids.timeZone} className="block text-sm font-medium text-slate-800">
            Time zone
          </label>
          <select id={ids.timeZone} value={form.timeZone} onChange={(e) => setForm({ ...form, timeZone: e.target.value })} className={input}>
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
          {fieldError('timeZone', ids.timeZone)}
        </div>
        <fieldset className="sm:col-span-2">
          <legend className="block text-sm font-medium text-slate-800">Type of business</legend>
          <div className="mt-2 flex flex-wrap gap-4">
            {types.map(([type, label]) => (
              <label key={type} className="flex items-center gap-2 text-sm text-slate-800">
                <input type="radio" name="businessType" checked={form.type === type} onChange={() => setForm({ ...form, type })} className="h-4 w-4 border-slate-300 text-brand-600" />
                {label}
              </label>
            ))}
          </div>
          <p className="mt-1 text-xs text-slate-500">It cannot be changed later.</p>
        </fieldset>
        {form.type === 'home_services' && (
          <fieldset>
            <legend className="block text-sm font-medium text-slate-800">Services</legend>
            <div className="mt-2 flex flex-wrap gap-3">
              {trades.map((trade) => (
                <label key={trade} className="flex items-center gap-2 text-sm text-slate-800">
                  <input
                    type="checkbox"
                    checked={form.trades.includes(trade)}
                    onChange={(e) => setForm({ ...form, trades: e.target.checked ? [...form.trades, trade] : form.trades.filter((t) => t !== trade) })}
                    className="h-4 w-4 rounded border-slate-300 text-brand-600"
                  />
                  {tradeLabel(trade)}
                </label>
              ))}
            </div>
            {errors.trades && <p className="mt-1 text-sm text-safety-fg">{errors.trades.join(' ')}</p>}
          </fieldset>
        )}
        <div className="flex flex-wrap items-center gap-3 sm:col-span-2">
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Creating…' : 'Create business'}
          </Button>
          <span className="text-sm text-slate-500">It starts open Mon–Fri 08:00–17:00, with a greeting that uses its name.</span>
        </div>
        {failure && (
          <p role="alert" className="text-sm text-safety-fg sm:col-span-2">
            {failure}
          </p>
        )}
      </form>
    </Card>
  )
}
