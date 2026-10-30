import { createContext, useContext } from 'react'
import type { ApiClient } from './client.ts'

export const ApiContext = createContext<ApiClient | null>(null)

export function useApi(): ApiClient {
  const client = useContext(ApiContext)
  if (!client) {
    throw new Error('useApi must be used inside <ApiProvider>.')
  }
  return client
}

/** Router state passed to the sign-in page: where to return after signing in. */
export interface SignInRedirectState {
  from?: string
}
