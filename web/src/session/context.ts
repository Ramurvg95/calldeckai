import { createContext, useContext } from 'react'
import type { Session } from './session.ts'

export interface SessionState {
  session: Session | null
  /** Why the last session ended, so the sign-in page can say so. Cleared by signing in. */
  ended: 'expired' | null
  signIn: (session: Session) => void
  signOut: (reason?: 'expired') => void
  /** Acts for this business from now on: sent as X-Tenant-Id (tenant-onboarding design O2). */
  selectBusiness: (tenantId: string) => void
}

export const SessionContext = createContext<SessionState | null>(null)

export function useSession(): SessionState {
  const state = useContext(SessionContext)
  if (!state) {
    throw new Error('useSession must be used inside <SessionProvider>.')
  }
  return state
}
