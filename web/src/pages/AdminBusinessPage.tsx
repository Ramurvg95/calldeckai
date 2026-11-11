import { useCallback, useEffect, useId, useMemo, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router'
import { ApiError, UnauthorizedError } from '../api/client.ts'
import { useApi } from '../api/context.ts'
import type { AdminBusiness, BusinessSettings } from '../api/types.ts'
import { Button } from '../components/Button.tsx'
import { Card } from '../components/Card.tsx'
import { Icon } from '../components/Icon.tsx'
import { Skeleton } from '../components/Skeleton.tsx'
import { MenuPanel } from '../menu/MenuPanel.tsx'
import { TeamPanel, type TeamActions } from '../team/TeamPanel.tsx'
import { SettingsPanel } from './SettingsPage.tsx'

type Tab = 'settings' | 'menu' | 'phone' | 'team'

const allTabs: { id: Tab; label: string; restaurantsOnly?: boolean }[] = [
  { id: 'settings', label: 'Settings' },
  { id: 'menu', label: 'Menu', restaurantsOnly: true },
  { id: 'phone', label: 'Phone number' },
  { id: 'team', label: 'Team and invitations' },
]

/** One business in the admin area (tenant-onboarding design O6): its settings, phone number and team. */
export function AdminBusinessPage() {
  const api = useApi()
  const id = useParams().id ?? ''
  const [tab, setTab] = useState<Tab>('settings')
  const [business, setBusiness] = useState<AdminBusiness | null | 'missing'>(null)
  const tabIds = useId()

  useEffect(() => {
    const controller = new AbortController()
    api.admin.listBusinesses({ signal: controller.signal }).then(
      (all) => setBusiness(all.find((b) => b.tenantId === id) ?? 'missing'),
      (failure: unknown) => {
        if (!(failure instanceof UnauthorizedError) && !controller.signal.aborted) {
          setBusiness('missing')
        }
      },
    )
    return () => controller.abort()
  }, [api, id])

  const loadSettings = useCallback((opts: { signal: AbortSignal }) => api.admin.getSettings(id, opts), [api, id])
  const saveSettings = useCallback((version: number, settings: BusinessSettings) => api.admin.saveSettings(id, version, settings), [api, id])
  const menuApi = useMemo(() => api.admin.menu(id), [api, id])
  const team = useMemo<TeamActions>(
    () => ({
      load: (opts) => api.admin.getTeam(id, opts),
      invite: (email, role) => api.admin.invite(id, email, role),
      resend: (inviteId) => api.admin.resendInvitation(id, inviteId),
      revoke: (inviteId) => api.admin.revokeInvitation(id, inviteId),
    }),
    [api, id],
  )

  if (business === null) {
    return <Skeleton label="Loading the business…" />
  }

  if (business === 'missing') {
    return (
      <section className="space-y-4">
        <h1 className="text-2xl font-semibold tracking-tight">Business not found</h1>
        <p className="text-slate-600">
          There is no business with the id {id}. <Link to="/admin" className="text-brand-700 underline">Back to all businesses</Link>
        </p>
      </section>
    )
  }

  return (
    <section className="space-y-6">
      <header>
        <Link to="/admin" className="inline-flex items-center gap-1 text-sm text-slate-500 hover:text-slate-700">
          <Icon name="chevronLeft" className="h-4 w-4" />
          All businesses
        </Link>
        <h1 className="mt-2 text-2xl font-semibold tracking-tight">{business.name}</h1>
        <p className="mt-1 text-sm text-slate-600">
          {business.tenantId} · {business.owners > 0 ? 'The owner has joined.' : 'The owner has not joined yet.'}
        </p>
      </header>

      {/* The menu is for restaurants only (business-types). */}
      <div role="tablist" aria-label="Business" className="flex flex-wrap gap-1 border-b border-slate-200">
        {allTabs.filter((t) => !t.restaurantsOnly || business.type === 'restaurant').map((t) => (
          <button
            key={t.id}
            type="button"
            role="tab"
            id={`${tabIds}-${t.id}`}
            aria-selected={tab === t.id}
            aria-controls={`${tabIds}-${t.id}-panel`}
            onClick={() => setTab(t.id)}
            className={`-mb-px border-b-2 px-4 py-2 text-sm font-medium ${tab === t.id ? 'border-brand-600 text-brand-700' : 'border-transparent text-slate-600 hover:text-slate-900'}`}
          >
            {t.label}
          </button>
        ))}
      </div>

      <div role="tabpanel" id={`${tabIds}-${tab}-panel`} aria-labelledby={`${tabIds}-${tab}`}>
        {tab === 'settings' && <SettingsPanel load={loadSettings} save={saveSettings} />}
        {tab === 'menu' && <MenuPanel api={menuApi} canEdit timeZone={null} />}
        {tab === 'phone' && <PhoneNumber business={business} onAssigned={setBusiness} />}
        {tab === 'team' && <TeamPanel actions={team} canEdit defaultRole="owner" timeZone={null} />}
      </div>
    </section>
  )
}

function PhoneNumber({ business, onAssigned }: { business: AdminBusiness; onAssigned: (business: AdminBusiness) => void }) {
  const api = useApi()
  const ids = { e164: useId(), provider: useId() }
  const [e164, setE164] = useState(business.phoneNumber ?? '')
  const [providerNumberId, setProviderNumberId] = useState('')
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [notice, setNotice] = useState<{ ok: boolean; text: string } | null>(null)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setErrors({})
    setNotice(null)
    try {
      const updated = await api.admin.assignPhoneNumber(business.tenantId, e164.trim(), providerNumberId.trim())
      onAssigned(updated)
      setNotice({ ok: true, text: `Calls to ${updated.phoneNumber} now reach ${updated.name}.` })
    } catch (failure: unknown) {
      if (failure instanceof UnauthorizedError) {
        return
      }
      if (failure instanceof ApiError && failure.status === 400) {
        setErrors((failure.problem as { errors?: Record<string, string[]> } | null)?.errors ?? {})
      } else {
        setNotice({ ok: false, text: failure instanceof ApiError && failure.status === 409 ? failure.message : 'The number could not be assigned.' })
      }
    }
  }

  const input = 'mt-1.5 block w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-sm focus:border-brand-600'
  return (
    <Card title="Assistant phone number">
      <form onSubmit={(e) => void submit(e)} className="grid gap-4 sm:grid-cols-2">
        <p className="text-sm text-slate-600 sm:col-span-2">
          The Vapi number callers dial. Find its id on the number's page in the Vapi dashboard.
          {business.phoneNumber ? ` Now: ${business.phoneNumber}.` : ' None yet.'}
        </p>
        <div>
          <label htmlFor={ids.e164} className="block text-sm font-medium text-slate-800">
            Number callers dial
          </label>
          <input id={ids.e164} type="tel" required placeholder="+12175550142" value={e164} onChange={(e) => setE164(e.target.value)} className={input} />
          {errors.e164 && <p className="mt-1 text-sm text-safety-fg">{errors.e164.join(' ')}</p>}
        </div>
        <div>
          <label htmlFor={ids.provider} className="block text-sm font-medium text-slate-800">
            Vapi phone number id
          </label>
          <input id={ids.provider} required value={providerNumberId} onChange={(e) => setProviderNumberId(e.target.value)} className={input} />
          {errors.providerNumberId && <p className="mt-1 text-sm text-safety-fg">{errors.providerNumberId.join(' ')}</p>}
        </div>
        <div className="sm:col-span-2">
          <Button type="submit" variant="primary">
            Assign number
          </Button>
        </div>
        {notice && (
          <p role={notice.ok ? 'status' : 'alert'} className={`text-sm sm:col-span-2 ${notice.ok ? 'text-success-fg' : 'text-safety-fg'}`}>
            {notice.text}
          </p>
        )}
      </form>
    </Card>
  )
}
