import { useMemo } from 'react'
import { useApi } from '../api/context.ts'
import { useBusiness } from '../business/context.ts'
import { MenuPanel } from '../menu/MenuPanel.tsx'

/** The restaurant's menu (restaurant-menu design M5): owners edit and publish; everyone marks items sold out. */
export function MenuPage() {
  const api = useApi()
  const { role, timeZone, businessName } = useBusiness()
  const menuApi = useMemo(() => api.menu, [api])

  return (
    <section className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Menu</h1>
        <p className="mt-1 text-sm text-slate-600">
          What callers can order from {businessName ?? 'the restaurant'}, at these prices.{' '}
          {role === 'owner' ? 'Edit the draft or upload a file, then publish.' : 'Only an owner can change the menu; anyone can mark an item sold out today.'}
        </p>
      </header>
      <MenuPanel api={menuApi} canEdit={role === 'owner'} timeZone={timeZone} />
    </section>
  )
}
