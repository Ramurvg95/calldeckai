import { createContext, useContext } from 'react'
import type { AuthConfig } from './hostedSignIn.ts'

/** Hosted sign-in, when this build has a /config.json (the AWS pilot); null in development. */
export interface AuthState {
  config: AuthConfig | null
  /** Leaves the dashboard for the hosted sign-in or sign-out page (replaced in tests). */
  redirect: (url: string) => void
}

export const AuthContext = createContext<AuthState>({ config: null, redirect: (url) => window.location.assign(url) })

export function useAuth(): AuthState {
  return useContext(AuthContext)
}
