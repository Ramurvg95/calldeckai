import { createContext, useContext } from 'react'
import type { Me } from '../api/types.ts'

/** The signed-in user's business, loaded once by the layout from /api/me. */
export const BusinessContext = createContext<Me | null>(null)

export function useBusiness(): Me {
  const business = useContext(BusinessContext)
  if (!business) {
    throw new Error('useBusiness must be used inside the signed-in layout.')
  }
  return business
}

/** Reloads the business (name, alert setup) after its settings change, without leaving the page. */
export const RefreshBusinessContext = createContext<() => void>(() => {})

export function useRefreshBusiness(): () => void {
  return useContext(RefreshBusinessContext)
}
