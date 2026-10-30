/**
 * The signed-in session: the user's bearer token and, for users in several businesses, which one to act for.
 *
 * Kept in sessionStorage: it stays in this browser tab only and is gone when the tab closes. That suits the development
 * token from `dotnet user-jwts`; Stage 2 replaces it with Cognito sign-in.
 */
export interface Session {
  token: string
  /** Sent as X-Tenant-Id; only needed when the user belongs to several businesses. */
  tenantId?: string
}

const storageKey = 'dispatch.session'

export function loadSession(): Session | null {
  try {
    const raw = sessionStorage.getItem(storageKey)
    if (!raw) {
      return null
    }
    const parsed = JSON.parse(raw) as Partial<Session>
    return typeof parsed.token === 'string' && parsed.token.length > 0
      ? { token: parsed.token, ...(typeof parsed.tenantId === 'string' && parsed.tenantId ? { tenantId: parsed.tenantId } : {}) }
      : null
  } catch {
    return null
  }
}

export function saveSession(session: Session): void {
  try {
    sessionStorage.setItem(storageKey, JSON.stringify(session))
  } catch {
    // Storage unavailable (for example a locked-down browser): the session lasts until the page reloads.
  }
}

export function clearSession(): void {
  try {
    sessionStorage.removeItem(storageKey)
  } catch {
    // Nothing stored.
  }
}
