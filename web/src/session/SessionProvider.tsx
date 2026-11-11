import { useMemo, useState, type ReactNode } from 'react'
import { SessionContext, type SessionState } from './context.ts'
import { clearSession, loadSession, saveSession, type Session } from './session.ts'

export function SessionProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(loadSession)
  const [ended, setEnded] = useState<SessionState['ended']>(null)

  const state = useMemo<SessionState>(
    () => ({
      session,
      ended,
      signIn: (next) => {
        saveSession(next)
        setEnded(null)
        setSession(next)
      },
      signOut: (reason) => {
        clearSession()
        setEnded(reason ?? null)
        setSession(null)
      },
      selectBusiness: (tenantId) => {
        if (!session || session.tenantId === tenantId) {
          return
        }
        const next = { ...session, tenantId }
        saveSession(next)
        setSession(next)
      },
    }),
    [session, ended],
  )

  return <SessionContext.Provider value={state}>{children}</SessionContext.Provider>
}
