import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { pilotAuth } from '../test/fixtures.ts'
import { server } from '../test/server.ts'
import { beginSignIn, codeChallenge, completeSignIn, loadAuthConfig, signOutUrl, SignInError } from './hostedSignIn.ts'

/** The state and verifier from the authorize URL and the token request, as Cognito would see them. */
function tokenEndpoint(idToken = 'id-token-abc') {
  const seen: URLSearchParams[] = []
  server.use(
    http.post(`${pilotAuth.domain}/oauth2/token`, async ({ request }) => {
      seen.push(new URLSearchParams(await request.text()))
      return HttpResponse.json({ id_token: idToken, access_token: 'access', token_type: 'Bearer', expires_in: 3600 })
    }),
  )
  return seen
}

// deploy-aws-pilot task 3.1 (design H6).
describe('hosted sign-in', () => {
  it('computes the S256 challenge of RFC 7636', async () => {
    expect(await codeChallenge('dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk')).toBe('E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM') // RFC 7636 appendix B
  })

  it('reads /config.json, or none when it is missing or not a sign-in config', async () => {
    server.use(http.get('/config.json', () => HttpResponse.json({ auth: pilotAuth })))
    expect(await loadAuthConfig()).toEqual(pilotAuth)

    server.use(http.get('/config.json', () => new HttpResponse(null, { status: 404 })))
    expect(await loadAuthConfig()).toBeNull()

    server.use(http.get('/config.json', () => HttpResponse.json({ auth: { domain: pilotAuth.domain } })))
    expect(await loadAuthConfig()).toBeNull()
  })

  it('sends the person to the hosted page with the code flow, PKCE and a state', async () => {
    const url = new URL(await beginSignIn(pilotAuth, '/menu'))

    expect(url.origin + url.pathname).toBe(`${pilotAuth.domain}/oauth2/authorize`)
    expect(Object.fromEntries([...url.searchParams].filter(([k]) => !['state', 'code_challenge'].includes(k)))).toEqual({
      response_type: 'code',
      client_id: 'client-123',
      redirect_uri: pilotAuth.redirectUri,
      scope: 'openid email profile',
      code_challenge_method: 'S256',
    })
    expect(url.searchParams.get('state')).toMatch(/^[A-Za-z0-9_-]{20,}$/)
    expect(url.searchParams.get('code_challenge')).toMatch(/^[A-Za-z0-9_-]{43}$/)
  })

  it('exchanges the code with the verifier and returns the ID token and the page to go back to', async () => {
    const seen = tokenEndpoint()
    const url = new URL(await beginSignIn(pilotAuth, '/join?code=abc'))
    const state = url.searchParams.get('state')!

    const result = await completeSignIn(pilotAuth, `?code=auth-code-1&state=${state}`)

    expect(result).toEqual({ token: 'id-token-abc', returnTo: '/join?code=abc' })
    const body = seen[0]!
    expect(Object.fromEntries([...body].filter(([k]) => k !== 'code_verifier'))).toEqual({
      grant_type: 'authorization_code',
      client_id: 'client-123',
      code: 'auth-code-1',
      redirect_uri: pilotAuth.redirectUri,
    })
    // The verifier is the one whose challenge went to the hosted page.
    expect(await codeChallenge(body.get('code_verifier')!)).toBe(url.searchParams.get('code_challenge'))
  })

  it('refuses a state it did not send, and a second use of the same return', async () => {
    tokenEndpoint()
    const state = new URL(await beginSignIn(pilotAuth)).searchParams.get('state')!

    await expect(completeSignIn(pilotAuth, '?code=c&state=someone-elses')).rejects.toBeInstanceOf(SignInError)
    await expect(completeSignIn(pilotAuth, `?code=c&state=${state}`)).rejects.toBeInstanceOf(SignInError) // the pending sign-in is gone
  })

  it('reports a cancelled sign-in and a failed exchange', async () => {
    await beginSignIn(pilotAuth)
    await expect(completeSignIn(pilotAuth, '?error=access_denied')).rejects.toThrow('cancelled')

    server.use(http.post(`${pilotAuth.domain}/oauth2/token`, () => HttpResponse.json({ error: 'invalid_grant' }, { status: 400 })))
    const state = new URL(await beginSignIn(pilotAuth)).searchParams.get('state')!
    await expect(completeSignIn(pilotAuth, `?code=c&state=${state}`)).rejects.toThrow('could not be completed')
  })

  it('never sends the person to another site after signing in', async () => {
    tokenEndpoint()
    for (const returnTo of ['https://evil.example/', '//evil.example/x', 'menu']) {
      const state = new URL(await beginSignIn(pilotAuth, returnTo)).searchParams.get('state')!
      expect((await completeSignIn(pilotAuth, `?code=c&state=${state}`)).returnTo).toBe('/')
    }
  })

  it('signs out through the hosted page, back to the dashboard', () => {
    const url = new URL(signOutUrl(pilotAuth))
    expect(url.origin + url.pathname).toBe(`${pilotAuth.domain}/logout`)
    expect(Object.fromEntries(url.searchParams)).toEqual({ client_id: 'client-123', logout_uri: 'https://d111.cloudfront.net/' })
  })
})
