import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import type { SessionInfo } from '../api/types.ts'
import { loadSession } from '../session/session.ts'
import { demoBusiness, meHandler, overviewHandler } from '../test/fixtures.ts'
import { renderApp } from '../test/renderApp.tsx'
import { server } from '../test/server.ts'

const signedIn = { token: 'good-token' }
const code = 'MSDpfG1_cdWZ7aQx9VbKc2mN4pRtYw3hJ8eLsUoA6fG' // 43 characters, like a real code
const notValid = 'This invitation link is not valid. It may have been used, revoked or expired. Ask for a new one.'

function invitation(accept: () => Response = () => HttpResponse.json({ tenantId: 'rapid-plumbing' })) {
  const accepted: unknown[] = []
  let joined = false
  server.use(
    http.get('/api/invitations/preview', ({ request }) =>
      new URL(request.url).searchParams.get('code') === code
        ? HttpResponse.json({ businessName: 'Rapid Plumbing', role: 'owner', expiresAtUtc: '2026-11-18T04:22:10Z' })
        : HttpResponse.json({ title: notValid }, { status: 400 }),
    ),
    http.post('/api/invitations/accept', async ({ request }) => {
      accepted.push(await request.json())
      const response = accept()
      joined = response.status === 200
      return response
    }),
    // After joining, the session lists the business.
    http.get('/api/session', () =>
      HttpResponse.json<SessionInfo>({ userId: 'u', platformAdmin: false, businesses: joined ? [{ tenantId: 'rapid-plumbing', name: 'Rapid Plumbing', role: 'owner', businessType: 'home_services' }] : [] }),
    ),
    meHandler({ ...demoBusiness, tenantId: 'rapid-plumbing', businessName: 'Rapid Plumbing' }),
    overviewHandler(),
  )
  return accepted
}

// tenant-onboarding task 5.2: the join page (design O6).
describe('join page', () => {
  it('sends a signed-out person to sign in and back to the invitation, code and all', async () => {
    invitation()
    const { router } = renderApp(`/join?code=${code}`)

    await screen.findByRole('heading', { name: 'Sign in to Dispatch AI' })
    await userEvent.type(screen.getByLabelText('Development token'), 'new-owner-token')
    await userEvent.click(screen.getByRole('button', { name: 'Sign in' }))

    expect(await screen.findByRole('heading', { name: 'Join your business' })).toBeInTheDocument()
    expect(router.state.location.search).toBe(`?code=${code}`)
    expect(await screen.findByText(/You are invited to join/)).toHaveTextContent('You are invited to join Rapid Plumbing as an owner.')
  })

  it('accepts, opens the business, and removes the code from the address', async () => {
    const accepted = invitation()
    const { router } = renderApp(`/join?code=${code}`, signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Accept and join' }))

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument()
    expect(accepted).toEqual([{ code }])
    expect(router.state.location.pathname).toBe('/')
    expect(router.state.location.search).toBe('')
    expect(loadSession()).toEqual({ token: 'good-token', tenantId: 'rapid-plumbing' })
    expect(JSON.stringify(sessionStorage)).not.toContain(code)
  })

  it('shows the one message for a link that cannot be used', async () => {
    invitation()
    renderApp('/join?code=used-or-unknown', signedIn)

    expect(await screen.findByRole('alert')).toHaveTextContent(notValid)
    expect(screen.queryByRole('button', { name: 'Accept and join' })).not.toBeInTheDocument()
  })

  it('says which address to sign in with when it is the wrong account', async () => {
    invitation(() => HttpResponse.json({ title: 'This invitation is for another address. Sign in with o***@rapid.example to accept it.' }, { status: 400 }))
    const { router } = renderApp(`/join?code=${code}`, signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Accept and join' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Sign in with o***@rapid.example to accept it.')
    expect(router.state.location.pathname).toBe('/join')
  })

  it('asks to wait after too many attempts', async () => {
    invitation(() => new HttpResponse(null, { status: 429 }))
    renderApp(`/join?code=${code}`, signedIn)

    await userEvent.click(await screen.findByRole('button', { name: 'Accept and join' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attempts. Wait a minute, then try again.')
  })

  it('explains a link with no code', async () => {
    renderApp('/join', signedIn)

    expect(await screen.findByRole('alert')).toHaveTextContent('This link has no invitation in it.')
    await waitFor(() => expect(screen.queryByText('Checking the invitation…')).not.toBeInTheDocument())
  })
})
