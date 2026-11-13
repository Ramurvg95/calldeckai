import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { AuthState } from '../auth/context.ts'
import { beginSignIn } from '../auth/hostedSignIn.ts'
import { loadSession } from '../session/session.ts'
import { memberHandlers, overviewHandler, pilotAuth } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

/** The pilot's sign-in, with every page change outside the dashboard recorded instead of followed. */
function hosted(): AuthState & { visited: string[] } {
  const visited: string[] = []
  return { config: pilotAuth, redirect: (url) => visited.push(url), visited }
}

function tokenEndpoint(idToken = 'id-token-from-cognito') {
  server.use(http.post(`${pilotAuth.domain}/oauth2/token`, () => HttpResponse.json({ id_token: idToken, expires_in: 3600 })))
}

// deploy-aws-pilot task 3.1 (design H6), spec hosted-sign-in.
describe('hosted sign-in pages', () => {
  // spec "Signing in"
  it('offers one button to the hosted page, remembering the page the person wanted', async () => {
    const auth = hosted()
    renderApp('/menu', undefined, auth)

    expect(await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })).toBeInTheDocument()
    expect(screen.queryByLabelText(/token/i)).not.toBeInTheDocument() // no development token box
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    await waitFor(() => expect(auth.visited).toHaveLength(1))
    expect(auth.visited[0]).toMatch(/^https:\/\/dispatch-pilot\.auth\.us-east-1\.amazoncognito\.com\/oauth2\/authorize\?/)
    expect(JSON.parse(sessionStorage.getItem('dispatch.signin')!)).toMatchObject({ returnTo: '/menu' })
  })

  // spec "Invited by link": back to the join page with its code.
  it('comes back from the hosted page signed in, to the page the person wanted', async () => {
    tokenEndpoint()
    server.use(...memberHandlers(), overviewHandler())
    const state = new URL(await beginSignIn(pilotAuth, '/join?code=invite-123')).searchParams.get('state')!

    const { router } = renderApp(`/auth/callback?code=c-1&state=${state}`, undefined, hosted())

    await waitFor(() => expect(router.state.location.pathname + router.state.location.search).toBe('/join?code=invite-123'))
    expect(loadSession()).toEqual({ token: 'id-token-from-cognito' })
  })

  it('explains a return it cannot use and offers a fresh sign-in', async () => {
    tokenEndpoint()
    await beginSignIn(pilotAuth, '/')

    const { router } = renderApp('/auth/callback?code=c-1&state=not-ours', undefined, hosted())

    expect(await screen.findByRole('alert')).toHaveTextContent('This sign-in link is not valid any more. Please sign in again.')
    expect(loadSession()).toBeNull()
    await userEvent.click(screen.getByRole('button', { name: 'Sign in again' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/sign-in'))
  })

  // spec "Shared computer"
  it('signs out through the hosted page, so the next visit asks for the password', async () => {
    server.use(...memberHandlers(), overviewHandler())
    const auth = hosted()
    renderApp('/', { token: 'id-token-from-cognito' }, auth)

    await screen.findByRole('heading', { name: 'Overview' })
    await userEvent.click(screen.getAllByRole('button', { name: 'Sign out' })[0]!)

    expect(loadSession()).toBeNull()
    expect(auth.visited).toEqual([`${pilotAuth.domain}/logout?client_id=client-123&logout_uri=https%3A%2F%2Fd111.cloudfront.net%2F`])
  })

  it('says when the session ended and sends the person back through the hosted page', async () => {
    server.use(http.get('/api/session', () => new HttpResponse(null, { status: 401 })))
    const auth = hosted()
    renderApp('/calls', { token: 'expired-id-token' }, auth)

    expect(await screen.findByText('Your session has ended. Please sign in again.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    await waitFor(() => expect(auth.visited).toHaveLength(1))
    expect(JSON.parse(sessionStorage.getItem('dispatch.signin')!)).toMatchObject({ returnTo: '/calls' })
  })

  it('keeps the development sign-in when there is no hosted sign-in', async () => {
    renderApp('/sign-in')

    expect(await screen.findByLabelText('Development token')).toBeInTheDocument()
  })
})
