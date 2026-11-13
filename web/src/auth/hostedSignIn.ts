/**
 * Hosted sign-in for the AWS pilot (deploy-aws-pilot design H6): Cognito's sign-in page with the authorization code
 * flow and PKCE. No library: a verifier and a state are kept for this tab only, the code is exchanged for the ID token,
 * and the ID token becomes the session, as the development token is. No refresh token is kept.
 */

/** The public sign-in settings the stack writes to /config.json. Nothing in it is secret. */
export interface AuthConfig {
  /** For example https://dispatch-ai-pilot.auth.us-east-1.amazoncognito.com */
  domain: string
  clientId: string
  redirectUri: string
  logoutUri: string
}

/** What a sign-in in progress keeps, until the sign-in page sends the person back. */
interface Pending {
  state: string
  verifier: string
  returnTo: string
}

const pendingKey = 'dispatch.signin'

export class SignInError extends Error {
  constructor(message: string) {
    super(message)
    this.name = 'SignInError'
  }
}

/** /config.json, when this build is hosted; null when there is none or it is not a sign-in config. */
export async function loadAuthConfig(fetchImpl: typeof fetch = fetch): Promise<AuthConfig | null> {
  try {
    const response = await fetchImpl('/config.json', { headers: { Accept: 'application/json' } })
    if (!response.ok) {
      return null
    }
    const auth = ((await response.json()) as { auth?: Partial<AuthConfig> }).auth
    return auth && [auth.domain, auth.clientId, auth.redirectUri, auth.logoutUri].every((v) => typeof v === 'string' && v.length > 0)
      ? (auth as AuthConfig)
      : null
  } catch {
    return null
  }
}

function base64Url(bytes: Uint8Array): string {
  let text = ''
  for (const byte of bytes) {
    text += String.fromCharCode(byte)
  }
  return btoa(text).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '')
}

function random(byteCount: number): string {
  return base64Url(crypto.getRandomValues(new Uint8Array(byteCount)))
}

/** The S256 code challenge for a verifier (RFC 7636 section 4.2). */
export async function codeChallenge(verifier: string): Promise<string> {
  return base64Url(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))))
}

/** Only a path on this site: a sign-in can never send the person to another site afterwards. */
function safeReturnTo(returnTo: string | undefined): string {
  return returnTo && returnTo.startsWith('/') && !returnTo.startsWith('//') ? returnTo : '/'
}

/** The URL of the hosted sign-in page for a new sign-in; remembers where to come back to. */
export async function beginSignIn(config: AuthConfig, returnTo?: string): Promise<string> {
  const pending: Pending = { state: random(16), verifier: random(32), returnTo: safeReturnTo(returnTo) }
  sessionStorage.setItem(pendingKey, JSON.stringify(pending))
  const query = new URLSearchParams({
    response_type: 'code',
    client_id: config.clientId,
    redirect_uri: config.redirectUri,
    scope: 'openid email profile',
    state: pending.state,
    code_challenge: await codeChallenge(pending.verifier),
    code_challenge_method: 'S256',
  })
  return `${config.domain}/oauth2/authorize?${query.toString()}`
}

/**
 * Finishes a sign-in on /auth/callback: the state must be the one this tab sent, then the code is exchanged (with the
 * verifier) for the ID token. The pending sign-in is removed either way, so a code cannot be replayed from this tab.
 */
export async function completeSignIn(config: AuthConfig, search: string, fetchImpl: typeof fetch = fetch): Promise<{ token: string; returnTo: string }> {
  const query = new URLSearchParams(search)
  let pending: Pending | null
  try {
    pending = JSON.parse(sessionStorage.getItem(pendingKey) ?? 'null') as Pending | null
  } catch {
    pending = null
  }
  sessionStorage.removeItem(pendingKey)

  if (query.get('error')) {
    throw new SignInError('Sign-in was cancelled or failed. Please try again.')
  }
  const code = query.get('code')
  if (!code || !pending || query.get('state') !== pending.state) {
    throw new SignInError('This sign-in link is not valid any more. Please sign in again.')
  }

  const response = await fetchImpl(`${config.domain}/oauth2/token`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({
      grant_type: 'authorization_code',
      client_id: config.clientId,
      code,
      redirect_uri: config.redirectUri,
      code_verifier: pending.verifier,
    }).toString(),
  })
  const tokens = response.ok ? ((await response.json()) as { id_token?: string }) : null
  if (!tokens?.id_token) {
    throw new SignInError('Sign-in could not be completed. Please try again.')
  }
  return { token: tokens.id_token, returnTo: safeReturnTo(pending.returnTo) }
}

/** Cognito's sign-out page: ends the hosted session too, then comes back to the dashboard. */
export function signOutUrl(config: AuthConfig): string {
  return `${config.domain}/logout?${new URLSearchParams({ client_id: config.clientId, logout_uri: config.logoutUri }).toString()}`
}
