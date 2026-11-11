import { createContext, useContext } from 'react'
import type { Me, SessionInfo } from '../api/types.ts'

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

/** The signed-in shell (tenant-onboarding design O6): the session's businesses and admin access, and the chosen business. */
export interface Shell {
  info: SessionInfo
  /** Null when the user is not a member of any business (yet). */
  me: Me | null
}

export const ShellContext = createContext<Shell | null>(null)

export function useShell(): Shell {
  const shell = useContext(ShellContext)
  if (!shell) {
    throw new Error('useShell must be used inside the signed-in layout.')
  }
  return shell
}
